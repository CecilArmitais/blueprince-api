using System.Collections.Generic;
using System.Text.Json;
using HutongGames.PlayMaker;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>Outcome of an import, with every problem it met.</summary>
    public sealed class FsmImportResult
    {
        public bool Ok => Problems.Count == 0 && Component != null;
        public PlayMakerFSM Component { get; internal set; }
        public List<string> Problems { get; } = new List<string>();

        /// <summary>
        /// Things the importer CHANGED rather than refused. Not failures - Ok ignores
        /// them - but never silent either, because the one place this importer must
        /// not be quietly lenient is the format people author by hand.
        /// </summary>
        public List<string> Notes { get; } = new List<string>();

        public int States { get; internal set; }
        public int Actions { get; internal set; }
        public int Params { get; internal set; }

        public override string ToString()
            => Ok
                ? $"imported '{Component.FsmName}': {States} state(s), {Actions} action(s), {Params} param(s)"
                  + (Notes.Count > 0 ? $", {Notes.Count} note(s)" : "")
                : $"import FAILED with {Problems.Count} problem(s)"
                  + (Problems.Count > 0 ? ": " + Problems[0] : "");
    }

    /// <summary>One entry in a batch: a document, where to put it, an optional rename.</summary>
    public sealed class FsmImportItem
    {
        public string Json { get; }
        public GameObject Host { get; }
        public string NameOverride { get; }

        public FsmImportItem(string json, GameObject host, string nameOverride = null)
        {
            Json = json;
            Host = host;
            NameOverride = nameOverride;
        }
    }

    /// <summary>Outcome of a batch. All or nothing: one failure rolls back every FSM.</summary>
    public sealed class FsmBatchImportResult
    {
        public List<FsmImportResult> Results { get; } = new List<FsmImportResult>();

        /// <summary>Batch-level problems - rollback notices, an empty batch.</summary>
        public List<string> Problems { get; } = new List<string>();

        public bool Ok
        {
            get
            {
                if (Problems.Count > 0 || Results.Count == 0) return false;
                for (var i = 0; i < Results.Count; i++)
                    if (!Results[i].Ok) return false;
                return true;
            }
        }

        public override string ToString()
        {
            if (Ok)
            {
                int states = 0, actions = 0;
                for (var i = 0; i < Results.Count; i++)
                { states += Results[i].States; actions += Results[i].Actions; }
                return $"imported {Results.Count} FSM(s): {states} state(s), {actions} action(s)";
            }

            var failed = 0;
            for (var i = 0; i < Results.Count; i++)
                if (!Results[i].Ok) failed++;
            return $"batch FAILED: {failed} of {Results.Count} FSM(s), nothing installed"
                   + (Problems.Count > 0 ? " - " + Problems[0] : "");
        }
    }

    /// <summary>
    /// Phase 6: rebuild an FSM from the JSON Phase 5 produced.
    ///
    /// ── THE ORDER IS THE WHOLE DESIGN ─────────────────────────────────────
    ///
    /// The graph is cyclic - transitions name states that may not exist yet - and
    /// Fsm.Init destroys hand-installed actions. So the passes are not stylistic:
    ///
    ///   1  create the Fsm and EVERY state by name, so transitions have targets
    ///   2  events, then transitions and globalTransitions
    ///   3  variables
    ///   4  ASSIGN to the component - Fsm.Init runs here and clears actions[]
    ///   5  install actions and resolve their parameters   &lt;- must be after 4
    ///   6  SaveActions, or the next Init throws step 5 away
    ///   7  read back and verify
    ///
    /// Steps 4-6 are the ordering trap that has appeared in every phase of this
    /// work. The importer is the one place it must be impossible to get wrong.
    ///
    /// ── AND ONE ORDER ABOVE THAT: RESERVE, THEN POPULATE ──────────────────
    ///
    /// FSMs reference each other. `FsmEventTarget.fsmComponent` is a direct
    /// PlayMakerFSM reference, encoded as &lt;objectRef&gt;#&lt;fsmName&gt;#&lt;ordinal&gt; and
    /// resolved by walking GetComponents&lt;PlayMakerFSM&gt;() on the target object. If
    /// the FSM it names has not been attached yet, that lookup does not merely
    /// return null - it reports a problem, and a problem tears the import down. So
    /// a set of mutually-referencing FSMs cannot be installed one at a time in ANY
    /// order, and even a one-way dependency forces the caller to topologically sort
    /// documents they did not write.
    ///
    /// The batch importer therefore runs in two passes across the whole set:
    ///
    ///   PASS 1  attach a blank, correctly-NAMED component for every document
    ///   PASS 2  populate each one
    ///
    /// After pass 1 every component is findable by name and ordinal, so pass 2
    /// resolves references in any direction. Populating replaces the blank Fsm on
    /// the component that already exists; the COMPONENT identity is what references
    /// point at, and that never changes, which is why references taken during pass 2
    /// stay valid.
    ///
    /// Ordinals are assigned by attach order, which is batch order. Two documents
    /// naming the same FSM on the same host land as #0 and #1 in the order given -
    /// and a `fsmComponent` ref carries the ordinal from the SOURCE game, so it only
    /// resolves if the destination arrangement matches.
    ///
    /// Known limit: `copyTo` creates its objects during pass 2, so one document
    /// referencing another's copyTo-created object is still order-dependent. No
    /// measured content does this; it would need a third pass, which is not built
    /// on speculation.
    ///
    /// ── PARTIAL IMPORTS ARE WORSE THAN NONE ───────────────────────────────
    ///
    /// A half-built FSM looks installed and misbehaves. On any failure every
    /// component the batch created is destroyed - the caller gets nothing and a list
    /// of reasons, rather than something that will fail later somewhere else. A
    /// single import is a batch of one, so it has always behaved this way.
    ///
    /// The parser is System.Text.Json rather than another hand-rolled thing: the
    /// writer was hand-rolled for output determinism, which is not a concern when
    /// reading, and parsers are where subtle bugs live.
    /// </summary>
    public static class FsmImport
    {
        /// <summary>Import one FSM. A batch of one - same passes, same rollback.</summary>
        public static FsmImportResult FromJson(string json, GameObject host, string nameOverride = null)
        {
            var batch = FromJsonBatch(new List<FsmImportItem>
                                          { new FsmImportItem(json, host, nameOverride) });
            return batch.Results.Count > 0
                ? batch.Results[0]
                : Failed(batch.Problems.Count > 0 ? batch.Problems[0] : "batch produced no result");
        }

        /// <summary>
        /// Import several FSMs that may reference each other. Every component is
        /// created blank first, then all are populated, so load order cannot null a
        /// cross-reference. All or nothing.
        /// </summary>
        public static FsmBatchImportResult FromJsonBatch(IList<FsmImportItem> items)
        {
            var batch = new FsmBatchImportResult();
            if (items == null || items.Count == 0)
            {
                batch.Problems.Add("batch is empty");
                return batch;
            }

            var docs     = new List<JsonDocument>();
            var reserved = new List<PlayMakerFSM>();
            var names    = new List<string>();

            try
            {
                // ── PASS 1: a blank, named component for every document ──────
                for (var i = 0; i < items.Count; i++)
                {
                    var result = new FsmImportResult();
                    batch.Results.Add(result);
                    docs.Add(null);
                    reserved.Add(null);
                    names.Add(null);

                    var item = items[i];
                    if (item == null)                    { result.Problems.Add("item is null");  continue; }
                    if (string.IsNullOrEmpty(item.Json)) { result.Problems.Add("json is empty"); continue; }
                    if (item.Host == null)               { result.Problems.Add("host is null");  continue; }

                    JsonDocument doc;
                    try { doc = JsonDocument.Parse(item.Json); }
                    catch (System.Exception e)
                    { result.Problems.Add("not valid JSON: " + e.Message); continue; }

                    docs[i]  = doc;
                    names[i] = item.NameOverride ?? Text(doc.RootElement, "name") ?? "FSM";

                    // Attach order IS ordinal order. See the class comment.
                    reserved[i]      = Reserve(item.Host, names[i]);
                    result.Component = reserved[i];
                }

                // ── PASS 2: populate, now that every component is findable ───
                for (var i = 0; i < items.Count; i++)
                {
                    if (reserved[i] == null) continue;
                    Populate(docs[i].RootElement, reserved[i], items[i].Host,
                             names[i], batch.Results[i]);
                }

                // ── all or nothing ───────────────────────────────────────────
                var failed = 0;
                for (var i = 0; i < batch.Results.Count; i++)
                    if (batch.Results[i].Problems.Count > 0) failed++;

                if (failed > 0)
                {
                    for (var i = 0; i < reserved.Count; i++)
                    {
                        if (reserved[i] == null) continue;
                        Object.DestroyImmediate(reserved[i]);
                        reserved[i] = null;
                        batch.Results[i].Component = null;
                    }

                    batch.Problems.Add(
                        $"{failed} of {items.Count} FSM(s) had problems; the whole batch was rolled back");
                    Plugin.Logger?.LogError(
                        "FsmImport: " + batch.Problems[batch.Problems.Count - 1] +
                        ". A half-built set looks installed and misbehaves, so nothing was left behind.");
                }
            }
            finally
            {
                for (var i = 0; i < docs.Count; i++) docs[i]?.Dispose();
            }

            return batch;
        }

        /// <summary>
        /// `"absent": true` - the wrapper OBJECT was missing in the source, as opposed
        /// to a wrapper holding null. Only `true` counts; `"absent": false` is the same
        /// as not saying it.
        /// </summary>
        private static bool IsAbsent(JsonElement spec)
            => spec.ValueKind == JsonValueKind.Object
               && spec.TryGetProperty("absent", out var flag)
               && flag.ValueKind == JsonValueKind.True;

        /// <summary>
        /// Can this kind's `.Value` legitimately be null, making `"value": null`
        /// meaningful rather than a mis-encoded absence?
        ///
        /// Only where Value is a reference. Object-valued wrappers (FsmGameObject,
        /// FsmObject, FsmMaterial, FsmTexture) are excluded because they do not encode
        /// through `value` at all - they use `ref`, where null is already expressible.
        /// </summary>
        private static bool CanHoldNullValue(FsmParamKind kind)
            => kind == FsmParamKind.FsmString;

        private static FsmImportResult Failed(string problem)
        {
            var r = new FsmImportResult();
            r.Problems.Add(problem);
            return r;
        }

        /// <summary>
        /// Pass 1: attach a component carrying nothing but its name.
        ///
        /// The empty arrays are not decoration. Fsm.Init runs on assignment and walks
        /// these collections; a null where it expects an array is the documented way
        /// to NRE a fresh PlayMakerFSM.
        /// </summary>
        private static PlayMakerFSM Reserve(GameObject host, string name)
        {
            var fsm = new Fsm();
            fsm.name              = name;
            fsm.states            = FsmArrays.Empty<FsmState>();
            fsm.events            = FsmArrays.Empty<FsmEvent>();
            fsm.globalTransitions = FsmArrays.Empty<FsmTransition>();
            fsm.variables         = new FsmVariables();

            var component = host.AddComponent<PlayMakerFSM>();
            component.Fsm = fsm;
            return component;
        }

        /// <summary>Pass 2: build the real Fsm and put it on the reserved component.</summary>
        private static void Populate(JsonElement root, PlayMakerFSM component, GameObject host,
                                     string name, FsmImportResult result)
        {
            var owner = host.transform;

            // ── 1. Fsm and every state, by name ──────────────────────────
            var fsm = new Fsm();
            fsm.name = name;
            fsm.description = Text(root, "description");
            fsm.globalTransitions = FsmArrays.Empty<FsmTransition>();
            fsm.variables = new FsmVariables();

            var stateElements = new List<JsonElement>();
            if (root.TryGetProperty("states", out var statesEl))
                foreach (var s in statesEl.EnumerateArray()) stateElements.Add(s);

            var states = new Il2CppInterop.Runtime.InteropTypes.Arrays
                             .Il2CppReferenceArray<FsmState>(stateElements.Count);
            for (var i = 0; i < stateElements.Count; i++)
            {
                var st = new FsmState(fsm);
                st.Name        = Text(stateElements[i], "name");
                st.Description = Text(stateElements[i], "description");
                st.IsSequence  = Flag(stateElements[i], "isSequence");
                st.Transitions = FsmArrays.Empty<FsmTransition>();
                states[i] = st;
            }
            fsm.states = states;
            fsm.StartState = Text(root, "startState");
            result.States = states.Length;

            // ── 2. events, then transitions ──────────────────────────────
            var events = new List<FsmEvent>();
            if (root.TryGetProperty("events", out var eventsEl))
                foreach (var e in eventsEl.EnumerateArray())
                {
                    var n = Text(e, "name");
                    if (string.IsNullOrEmpty(n)) continue;
                    events.Add(FsmEvent.GetFsmEvent(n) ?? new FsmEvent(n));
                }
            var eventArray = new Il2CppInterop.Runtime.InteropTypes.Arrays
                                 .Il2CppReferenceArray<FsmEvent>(events.Count);
            for (var i = 0; i < events.Count; i++) eventArray[i] = events[i];
            fsm.events = eventArray;

            for (var i = 0; i < stateElements.Count; i++)
                states[i].Transitions = BuildTransitions(stateElements[i], "transitions", fsm, result);
            fsm.globalTransitions = BuildTransitions(root, "globalTransitions", fsm, result);

            // ── 3. variables ─────────────────────────────────────────────
            if (root.TryGetProperty("variables", out var varsEl))
                foreach (var v in varsEl.EnumerateArray())
                    BuildVariable(fsm, v, owner, result);

            // ── 4. ASSIGN. Init runs here and clears actions[]. ──────────
            component.Fsm = fsm;

            // ── 5 & 6. actions, then persist ─────────────────────────────
            for (var i = 0; i < stateElements.Count; i++)
            {
                var state = fsm.States[i];
                if (!stateElements[i].TryGetProperty("actions", out var actionsEl)) continue;

                var built = new List<FsmStateAction>();
                foreach (var a in actionsEl.EnumerateArray())
                {
                    var action = BuildAction(a, owner, result);
                    if (action != null) built.Add(action);
                }

                var arr = new Il2CppInterop.Runtime.InteropTypes.Arrays
                              .Il2CppReferenceArray<FsmStateAction>(built.Count);
                for (var k = 0; k < built.Count; k++)
                {
                    arr[k] = built[k];
                    result.Actions++;
                }
                state.Actions = arr;

                for (var k = 0; k < built.Count; k++)
                {
                    built[k].Init(state);
                    if (built[k].Owner == null) built[k].Owner = host;
                }

                var commit = FsmCommit.Commit(state);
                if (!commit.Ok)
                    result.Problems.Add($"state '{state.Name}': {commit.Failure}");
            }

            // No relink pass here: FsmCommit.Commit reloads every state it commits,
            // so the actions installed above are already the ones PlayMaker would
            // build, with bindings resolved and wiring set.
        }

        // ── transitions ──────────────────────────────────────────────────────

        private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<FsmTransition>
            BuildTransitions(JsonElement holder, string property, Fsm fsm, FsmImportResult result)
        {
            var list = new List<FsmTransition>();
            if (holder.TryGetProperty(property, out var el))
                foreach (var t in el.EnumerateArray())
                {
                    var evName = Text(t, "event");
                    var toState = Text(t, "toState");

                    var tr = new FsmTransition();
                    tr.ToState = toState;
                    var ev = fsm.FindEvent(evName) ?? FsmEvent.GetFsmEvent(evName);
                    if (ev != null) tr.FsmEvent = ev;

                    // Reported, not refused: an FSM may legitimately be imported
                    // before the state it points at exists, and CopyAllStates showed
                    // that judging each transition in isolation is wrong.
                    if (!string.IsNullOrEmpty(toState) && !fsm.HasState(toState))
                        result.Problems.Add($"transition on '{evName}' targets missing state '{toState}'");

                    list.Add(tr);
                }

            var arr = new Il2CppInterop.Runtime.InteropTypes.Arrays
                          .Il2CppReferenceArray<FsmTransition>(list.Count);
            for (var i = 0; i < list.Count; i++) arr[i] = list[i];
            return arr;
        }

        // ── variables ────────────────────────────────────────────────────────

        private static void BuildVariable(Fsm fsm, JsonElement el, Transform owner, FsmImportResult result)
        {
            var name = Text(el, "name");
            var type = Text(el, "type");
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(type)) return;
            if (!el.TryGetProperty("value", out var v)) v = default;

            NamedVariable made = null;
            switch (type)
            {
                case "FsmInt":    { var x = new FsmInt(name);    x.Value = Int(v, "value");   made = x; break; }
                case "FsmFloat":  { var x = new FsmFloat(name);  x.Value = Flt(v, "value");   made = x; break; }
                case "FsmBool":   { var x = new FsmBool(name);   x.Value = Flag(v, "value");  made = x; break; }
                case "FsmString": { var x = new FsmString(name); x.Value = Text(v, "value");  made = x; break; }
                case "FsmVector2":
                { var x = new FsmVector2(name); x.Value = new Vector2(Flt(v,"x"), Flt(v,"y")); made = x; break; }
                case "FsmVector3":
                { var x = new FsmVector3(name); x.Value = new Vector3(Flt(v,"x"), Flt(v,"y"), Flt(v,"z")); made = x; break; }
                case "FsmColor":
                { var x = new FsmColor(name); x.Value = new Color(Flt(v,"r"), Flt(v,"g"), Flt(v,"b"), Flt(v,"a")); made = x; break; }
                case "FsmQuaternion":
                { var x = new FsmQuaternion(name); x.Value = new Quaternion(Flt(v,"x"), Flt(v,"y"), Flt(v,"z"), Flt(v,"w")); made = x; break; }
                case "FsmRect":
                { var x = new FsmRect(name); x.Value = new Rect(Flt(v,"x"), Flt(v,"y"), Flt(v,"w"), Flt(v,"h")); made = x; break; }
                case "FsmGameObject":
                {
                    var x = new FsmGameObject(name);
                    if (FsmRef.TryResolve(Text(v, "ref"), owner, out var obj, out var problem))
                        x.Value = obj == null ? null : obj.TryCast<GameObject>();
                    else result.Problems.Add($"variable '{name}': {problem}");
                    made = x; break;
                }
                default:
                    result.Problems.Add($"variable '{name}': unsupported type '{type}'");
                    return;
            }

            if (made != null) FsmStructure.AddVariable(fsm, made);
        }

        // ── actions ──────────────────────────────────────────────────────────

        private static FsmStateAction BuildAction(JsonElement el, Transform owner, FsmImportResult result)
        {
            var typeName = Text(el, "type");
            if (string.IsNullOrEmpty(typeName)) { result.Problems.Add("action with no type"); return null; }

            var type = ResolveType(typeName);
            if (type == null) { result.Problems.Add($"unknown action type '{typeName}'"); return null; }

            Il2CppSystem.Object made;
            try { made = Il2CppSystem.Activator.CreateInstance(type); }
            catch (System.Exception e)
            { result.Problems.Add($"cannot construct '{typeName}': {e.Message}"); return null; }

            var action = made?.TryCast<FsmStateAction>();
            if (action == null) { result.Problems.Add($"'{typeName}' is not an FsmStateAction"); return null; }

            action.Enabled = !el.TryGetProperty("enabled", out var en) || en.GetBoolean();

            if (el.TryGetProperty("params", out var pars))
                foreach (var p in pars.EnumerateObject())
                {
                    result.Params++;
                    if (!FsmReflect.TryFindField(action, p.Name, out var field))
                    {
                        result.Problems.Add($"{typeName}: no field '{p.Name}'");
                        continue;
                    }
                    ApplyParam(action, field, p.Value, owner, typeName, result);
                }

            return action;
        }

        private static void ApplyParam(FsmStateAction action, FsmParam field, JsonElement spec,
                                       Transform owner, string typeName, FsmImportResult result)
        {
            var label = $"{typeName}.{field.Name}";

            // ── "absent": the SOURCE HAD NO WRAPPER. Reproduce the absence. ───
            //
            // Not "an unset value" - the absence of the value holder itself. Building
            // a default in its place would stop import being the inverse of export.
            //
            // An earlier version substituted a default here, on the grounds that a null
            // wrapper NREs when PlayMaker reads .Value in OnEnter. That was wrong twice
            // over: it made the round trip lossy in exactly the format people author by
            // hand, and it was inconsistent - FsmEvent nulls were preserved while value
            // nulls were repaired, for no reason a caller could predict. A crash in the
            // SOURCE is the source's defect to see and fix. Diagnose, do not mutate.
            //
            // Checked before the array branch: a null array FIELD is absent too, and
            // has no "items" to complain about.
            if (IsAbsent(spec))
            {
                if (!FsmReflect.TryWriteRaw(action, field, null, out var absentFailure))
                {
                    result.Problems.Add($"{label}: {absentFailure}");
                    return;
                }

                // A null FsmEvent is ordinary - an unset optional event, 100222 of them
                // in this game - and PlayMaker's loader leaves those alone, so they
                // round-trip. A null VALUE wrapper does not survive: the commit reload
                // builds a default in its place. Say so, rather than letting a document
                // quietly mean something different once loaded.
                if (field.Kind != FsmParamKind.FsmEvent)
                    result.Notes.Add(
                        $"{label}: marked absent, but PlayMaker's loader builds a default " +
                        $"{field.Kind} on commit, so absence is not preserved for value " +
                        "wrappers. Set a value in the source if you care what it holds.");
                return;
            }

            // ── "value": null means the wrapper EXISTS and holds null ────────
            //
            // Legal only where Value is a reference. For a float, an int or a bool it
            // is not expressible, so it is refused rather than read as 0/false - which
            // is what the old code silently did. The message names the right key,
            // because "your document is wrong" is only useful with "here is the form
            // you wanted".
            if (spec.ValueKind == JsonValueKind.Object
                && spec.TryGetProperty("value", out var explicitValue)
                && explicitValue.ValueKind == JsonValueKind.Null
                && Text(spec, "var") == null
                && !CanHoldNullValue(field.Kind))
            {
                result.Problems.Add(
                    $"{label}: 'value' is null, but {field.Kind}.Value cannot be null. " +
                    "Use \"absent\": true if the wrapper itself is missing.");
                return;
            }

            // ── arrays ────────────────────────────────────────────────────────
            // Element type comes from the FIELD, not from the JSON: an
            // Il2CppReferenceArray is strongly typed, and building FsmFloat[] as
            // FsmVar[] would fail at assignment rather than at the element that is
            // actually wrong.
            if (field.IsArray)
            {
                if (!spec.TryGetProperty("items", out var items)
                    || items.ValueKind != JsonValueKind.Array)
                {
                    result.Problems.Add($"{label}: array parameter has no 'items'");
                    return;
                }

                var elementType = field.Field.FieldType.GetElementType();
                if (elementType == null)
                {
                    result.Problems.Add($"{label}: cannot determine array element type");
                    return;
                }

                var count = items.GetArrayLength();
                var arr = Il2CppSystem.Array.CreateInstance(elementType, count);
                var index = 0;
                foreach (var item in items.EnumerateArray())
                {
                    var element = BuildValue(field, item, owner, $"{label}[{index}]", result);
                    if (element != null) arr.SetValue(element, index);
                    index++;
                }

                if (!FsmReflect.TryWriteRaw(action, field, arr, out var arrFailure))
                    result.Problems.Add($"{label}: {arrFailure}");
                return;
            }


            var value = BuildValue(field, spec, owner, label, result);
            if (value == null) return;

            if (!FsmReflect.TryWriteRaw(action, field, value, out var failure))
                result.Problems.Add($"{label}: {failure}");
        }

        private static Il2CppSystem.Object BuildValue(FsmParam field, JsonElement spec,
                                                            Transform owner, string label,
                                                            FsmImportResult result)
        {
            var kind = field.Kind;
            // A "var" key means this parameter REFERENCES an FSM variable. It must be
            // rebuilt as a reference, not as whatever value that variable currently
            // holds - one parameter in five is bound, so getting this wrong would
            // freeze a fifth of the machine.
            var boundTo = Text(spec, "var");

            // An absent wrapper as an ARRAY ELEMENT. The non-array case is intercepted
            // by ApplyParam before it gets here; this is the same idea one level down,
            // where returning null leaves the slot null rather than filling it with a
            // default nobody asked for.
            if (IsAbsent(spec)) return null;

            switch (kind)
            {
                case FsmParamKind.FsmInt:
                { var x = new FsmInt(boundTo ?? ""); if (boundTo == null) x.Value = Int(spec, "value"); return x; }
                case FsmParamKind.FsmFloat:
                { var x = new FsmFloat(boundTo ?? ""); if (boundTo == null) x.Value = Flt(spec, "value"); return x; }
                case FsmParamKind.FsmBool:
                { var x = new FsmBool(boundTo ?? ""); if (boundTo == null) x.Value = Flag(spec, "value"); return x; }
                case FsmParamKind.FsmString:
                { var x = new FsmString(boundTo ?? ""); if (boundTo == null) x.Value = Text(spec, "value"); return x; }
                case FsmParamKind.FsmVector2:
                { var x = new FsmVector2(boundTo ?? ""); if (boundTo == null) x.Value = new Vector2(Flt(spec,"x"), Flt(spec,"y")); return x; }
                case FsmParamKind.FsmVector3:
                { var x = new FsmVector3(boundTo ?? ""); if (boundTo == null) x.Value = new Vector3(Flt(spec,"x"), Flt(spec,"y"), Flt(spec,"z")); return x; }
                case FsmParamKind.FsmColor:
                { var x = new FsmColor(boundTo ?? ""); if (boundTo == null) x.Value = new Color(Flt(spec,"r"), Flt(spec,"g"), Flt(spec,"b"), Flt(spec,"a")); return x; }
                case FsmParamKind.FsmQuaternion:
                { var x = new FsmQuaternion(boundTo ?? ""); if (boundTo == null) x.Value = new Quaternion(Flt(spec,"x"), Flt(spec,"y"), Flt(spec,"z"), Flt(spec,"w")); return x; }
                case FsmParamKind.FsmRect:
                { var x = new FsmRect(boundTo ?? ""); if (boundTo == null) x.Value = new Rect(Flt(spec,"x"), Flt(spec,"y"), Flt(spec,"w"), Flt(spec,"h")); return x; }

                case FsmParamKind.FsmGameObject:
                {
                    var x = new FsmGameObject(boundTo ?? "");
                    if (boundTo != null) return x;          // a reference, not a value

                    if (TryResolveRef(spec, owner, label, result, out var o))
                        x.Value = o == null ? null : o.TryCast<GameObject>();
                    return x;
                }

                case FsmParamKind.FsmEvent:
                {
                    var n = Text(spec, "event");
                    return string.IsNullOrEmpty(n) ? null : (Il2CppSystem.Object)(FsmEvent.GetFsmEvent(n) ?? new FsmEvent(n));
                }

                case FsmParamKind.RawBool:   return Flag(spec, "value");
                case FsmParamKind.RawInt:    return Int(spec, "value");

                case FsmParamKind.RawEnum:
                {
                    // Rebuilt against the FIELD's own declared type, never the type
                    // NAME in the document. The field is authoritative; a document
                    // naming a type this build does not have would otherwise produce a
                    // value of the wrong type that writes without complaint.
                    var enumType = field.IsArray
                        ? field.Field.FieldType.GetElementType()
                        : field.Field.FieldType;
                    if (enumType == null || !enumType.IsEnum)
                    {
                        result.Problems.Add($"{label}: classified RawEnum but the field is not an enum.");
                        return null;
                    }

                    // NAME first - it is the stable identity and survives an enum
                    // gaining members. A combined flags value ("A, B") and an
                    // undefined one ("5") both parse, so this is not a narrow path.
                    var name = Text(spec, "name");
                    if (!string.IsNullOrEmpty(name))
                    {
                        try { return Il2CppSystem.Enum.Parse(enumType, name); }
                        catch (System.Exception)
                        {
                            result.Notes.Add(
                                $"{label}: '{name}' is not a member of {enumType.Name}; fell back to the " +
                                "numeric value. The enum may have changed between game versions.");
                        }
                    }

                    if (!spec.TryGetProperty("value", out var numeric)
                        || numeric.ValueKind != JsonValueKind.Number)
                    {
                        result.Problems.Add(
                            $"{label}: no usable enum name and no numeric value to fall back to.");
                        return null;
                    }

                    try { return Il2CppSystem.Enum.ToObject(enumType, numeric.GetInt32()); }
                    catch (System.Exception e)
                    {
                        result.Problems.Add($"{label}: cannot build {enumType.Name} - {e.Message}");
                        return null;
                    }
                }
                case FsmParamKind.RawFloat:  return Flt(spec, "value");
                case FsmParamKind.RawString: return (Il2CppSystem.String)(Text(spec, "value") ?? "");

                // ── composites ───────────────────────────────────────────────
                // Not exotic despite the band: FsmOwnerDefault is 46 fields on one
                // rig and FsmEventTarget carries every SendEvent target in the game.
                case FsmParamKind.FsmOwnerDefault:
                    return BuildOwnerDefault(spec, owner, label, result);

                case FsmParamKind.FsmEventTarget:
                {
                    var t = new FsmEventTarget();
                    var targetName = Text(spec, "target");
                    if (ParseEnum("HutongGames.PlayMaker.FsmEventTarget+EventTarget",
                                  targetName, out var targetVal, out var enumProblem))
                        t.target = (FsmEventTarget.EventTarget)targetVal;
                    else if (targetName != null)
                        result.Problems.Add($"{label}.target: {enumProblem}");

                    var excl = new FsmBool(""); excl.Value = Flag(spec, "excludeSelf");
                    t.excludeSelf = excl;
                    var kids = new FsmBool(""); kids.Value = Flag(spec, "sendToChildren");
                    t.sendToChildren = kids;
                    var fn = new FsmString(""); fn.Value = Text(spec, "fsmName");
                    t.fsmName = fn;

                    if (spec.TryGetProperty("gameObject", out var goSpec)
                        && goSpec.ValueKind == JsonValueKind.Object)
                    {
                        var nested = BuildOwnerDefault(goSpec, owner, label + ".gameObject", result);
                        t.gameObject = nested?.TryCast<FsmOwnerDefault>();
                    }

                    var compRef = Text(spec, "fsmComponent");
                    if (compRef != null)
                    {
                        if (FsmRef.TryResolveComponent(compRef, owner, out var comp, out var compProblem))
                            t.fsmComponent = comp;
                        else
                            result.Problems.Add($"{label}.fsmComponent: {compProblem}");
                    }
                    return t;
                }

                case FsmParamKind.FsmVar:
                {
                    // A tagged union with every slot present. All of them are written
                    // back rather than trusting objectType to say which is live -
                    // the exporter emits all of them, so anything less would not
                    // round-trip byte-identically.
                    var fv = new FsmVar();
                    fv.variableName = Text(spec, "variableName");
                    fv.objectType   = Text(spec, "objectType");
                    fv.useVariable  = Flag(spec, "useVariable");
                    fv.floatValue   = Flt(spec, "float");
                    fv.intValue     = Int(spec, "int");
                    fv.boolValue    = Flag(spec, "bool");
                    fv.stringValue  = Text(spec, "string");
                    fv.vector4Value = new Vector4(Flt(spec, "x"), Flt(spec, "y"),
                                                  Flt(spec, "z"), Flt(spec, "w"));

                    // objectRef carries its own copy instruction under a distinct key,
                    // because an FsmVar already uses "ref"-free naming for its slots.
                    var objRef = Text(spec, "objectRef");
                    if (objRef != null)
                    {
                        if (FsmRef.TryResolve(objRef, owner, out var o, out var refProblem))
                        {
                            var objCopyTo = Text(spec, "objectCopyTo");
                            if (objCopyTo != null && o != null)
                            {
                                if (TryWalkRelative(owner, objCopyTo, out var dest, out var wp))
                                {
                                    var existing = dest.Find(o.name);
                                    if (existing != null) o = existing.gameObject;
                                    else
                                    {
                                        var name = o.name;
                                        var clone = Object.Instantiate(o);
                                        clone.name = name;
                                        var ct = clone.TryCast<GameObject>()?.transform;
                                        if (ct != null) ct.SetParent(dest, false);
                                        o = clone;
                                    }
                                }
                                else result.Problems.Add($"{label}.objectCopyTo '{objCopyTo}' - {wp}");
                            }
                            fv.objectReference = o;
                        }
                        else
                            result.Problems.Add($"{label}.objectRef: {refProblem}");
                    }
                    return fv;
                }

                // ── other object-reference wrappers ──────────────────────────
                //
                // "No measured FSM has required one yet" was wrong, and wrong by a lot:
                // 7229 references across the game land here, and every door carries
                // three. It read as true because the accepted subject - Nook's item rig
                // - happens to use none, the same blind spot that let RawEnum ship
                // unimplemented. Two holes, one cause: a single subject standing in for
                // a population nobody had counted.
                case FsmParamKind.FsmObject:
                {
                    var x = new FsmObject(boundTo ?? "");
                    if (boundTo != null) return x;
                    if (TryResolveAsset(spec, owner, label, result, out var o)) x.Value = o;
                    return x;
                }
                case FsmParamKind.FsmMaterial:
                {
                    var x = new FsmMaterial(boundTo ?? "");
                    if (boundTo != null) return x;
                    if (TryResolveAsset(spec, owner, label, result, out var o))
                        x.Value = o == null ? null : o.TryCast<Material>();
                    return x;
                }
                case FsmParamKind.FsmTexture:
                {
                    var x = new FsmTexture(boundTo ?? "");
                    if (boundTo != null) return x;
                    if (TryResolveAsset(spec, owner, label, result, out var o))
                        x.Value = o == null ? null : o.TryCast<Texture>();
                    return x;
                }

                // A bare UnityEngine.Object field, with no PlayMaker wrapper around it.
                case FsmParamKind.RawUnityObject:
                {
                    TryResolveAsset(spec, owner, label, result, out var o);
                    return o;
                }

                default:
                    result.Problems.Add($"{label}: rebuilding {kind} is not implemented");
                    return null;
            }
        }

        /// <summary>
        /// Resolve a reference, and honour its copyTo instruction if it has one.
        ///
        /// BIND (copyTo null) is the default and the safe one: the reference points at
        /// the object it always pointed at. Correct for pooled prefabs, scene
        /// singletons, and anything shared - and because it is what you get by NOT
        /// thinking about it, a KEY A prefab is never accidentally duplicated.
        ///
        /// COPY (copyTo set) is what porting an FSM into a new room actually needs:
        /// bring the author's marker along as an independent object under the new
        /// host, so editing it cannot reach back into the room it came from.
        ///
        /// Idempotent. Re-importing the same JSON onto the same host binds to the
        /// existing copy rather than making a second one - otherwise a re-import
        /// silently doubles every copied object.
        /// </summary>
        private static bool TryResolveRef(JsonElement spec, Transform owner, string label,
                                          FsmImportResult result, out Object resolved)
        {
            resolved = null;

            var encoded = Text(spec, "ref");
            if (encoded == null) return true;                 // legitimately unset

            if (!FsmRef.TryResolve(encoded, owner, out resolved, out var problem))
            {
                result.Problems.Add($"{label}: {problem}");
                return false;
            }
            if (resolved == null) return true;

            var copyTo = Text(spec, "copyTo");
            if (copyTo == null) return true;                  // bind, do not copy

            if (!TryWalkRelative(owner, copyTo, out var destination, out var walkProblem))
            {
                // Deliberately NOT creating the missing hierarchy. Manufacturing
                // objects an author only implied is a much bigger commitment than
                // refusing, and this importer already tears down rather than shipping
                // something half-built.
                result.Problems.Add($"{label}: copyTo '{copyTo}' - {walkProblem}");
                return false;
            }

            var sourceName = resolved.name;
            var existing = destination.Find(sourceName);
            if (existing != null) { resolved = existing.gameObject; return true; }

            var clone = Object.Instantiate(resolved);
            clone.name = sourceName;                          // Instantiate appends "(Clone)"
            var cloneTransform = clone.TryCast<GameObject>()?.transform;
            if (cloneTransform == null)
            {
                result.Problems.Add($"{label}: copyTo target is not a GameObject");
                return false;
            }
            cloneTransform.SetParent(destination, false);
            resolved = clone;
            return true;
        }

        /// <summary>
        /// Resolve a reference to an ASSET - AudioClip, Material, Mesh, ScriptableObject.
        ///
        /// Separate from <see cref="TryResolveRef"/> for one reason: <c>copyTo</c> is
        /// meaningless here and its machinery is actively wrong. Copying means clone,
        /// then reparent under the owner, and an asset has nothing to reparent - the
        /// general path would Instantiate a duplicate AudioClip, fail to find a
        /// transform on it, report a confusing error and leave the clone behind. So it
        /// is refused up front, by name, before anything is created.
        ///
        /// Returns false only when a reference was PRESENT and could not be honoured.
        /// An absent ref is a legitimately null value, not a failure.
        /// </summary>
        private static bool TryResolveAsset(JsonElement spec, Transform owner, string label,
                                            FsmImportResult result, out Object resolved)
        {
            resolved = null;

            var encoded = Text(spec, "ref");
            if (encoded == null) return true;                 // legitimately unset

            if (Text(spec, "copyTo") != null)
            {
                result.Problems.Add(
                    $"{label}: copyTo is not meaningful for an asset reference - "
                    + "there is no hierarchy to copy it into");
                return false;
            }

            if (!FsmRef.TryResolve(encoded, owner, out resolved, out var problem))
            {
                result.Problems.Add($"{label}: {problem}");
                resolved = null;
                return false;
            }
            return true;
        }

        /// <summary>
        /// Walk a path relative to the FSM's owner, supporting ".." to go up.
        ///
        /// Written by hand rather than via Transform.Find, which is not documented to
        /// understand ".." - and the whole point of this field is jogging up out of a
        /// door and back down into the room's lighting, which needs it. An empty path
        /// means the owner itself.
        /// </summary>
        private static bool TryWalkRelative(Transform owner, string path,
                                            out Transform destination, out string problem)
        {
            destination = owner;
            problem = null;
            if (owner == null) { problem = "no owner to walk from"; return false; }
            if (string.IsNullOrEmpty(path)) return true;

            var parts = path.Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part.Length == 0 || part == ".") continue;

                if (part == "..")
                {
                    if (destination.parent == null)
                    { problem = $"'..' past the root at segment {i}"; return false; }
                    destination = destination.parent;
                    continue;
                }

                var next = destination.Find(part);
                if (next == null)
                { problem = $"no child '{part}' under '{destination.name}'"; return false; }
                destination = next;
            }
            return true;
        }

        /// <summary>
        /// Rebuild an FsmOwnerDefault: an owner-option plus an FsmGameObject that may
        /// itself be a literal or a variable reference.
        ///
        /// Shared, because FsmEventTarget nests one - wrappers containing wrappers is
        /// a real shape in this data, not a theoretical one.
        /// </summary>
        private static Il2CppSystem.Object BuildOwnerDefault(JsonElement spec, Transform owner,
                                                             string label, FsmImportResult result)
        {
            var od = new FsmOwnerDefault();

            var optionName = Text(spec, "ownerOption");
            if (ParseEnum("HutongGames.PlayMaker.OwnerDefaultOption", optionName,
                          out var optionVal, out var problem))
                od.OwnerOption = (OwnerDefaultOption)optionVal;
            else if (optionName != null)
                result.Problems.Add($"{label}.ownerOption: {problem}");

            var bound = Text(spec, "var");
            var go = new FsmGameObject(bound ?? "");
            if (bound == null && TryResolveRef(spec, owner, label, result, out var o))
                go.Value = o == null ? null : o.TryCast<GameObject>();
            od.GameObject = go;
            return od;
        }

        /// <summary>
        /// An enum's integer value from its name.
        ///
        /// Enum.Parse rather than a hardcoded map: both enums were measured
        /// (UseOwner=0/SpecifyGameObject=1; Self=0 through SubFSMs=6) and their
        /// values happen to follow declaration order, but hardcoding that would
        /// break silently if PlayMaker ever inserted a member. The measurement was
        /// worth doing precisely because the ordering could NOT be assumed.
        /// </summary>
        private static bool ParseEnum(string enumTypeName, string valueName,
                                      out int value, out string problem)
        {
            value = 0;
            problem = null;
            if (string.IsNullOrEmpty(valueName)) { problem = "no value given"; return false; }

            var type = ResolveType(enumTypeName);
            if (type == null) { problem = $"enum type '{enumTypeName}' not found"; return false; }

            try
            {
                var parsed = Il2CppSystem.Enum.Parse(type, valueName);
                value = Il2CppSystem.Convert.ToInt32(parsed);
                return true;
            }
            catch (System.Exception e)
            {
                problem = $"'{valueName}' is not a member of {enumTypeName}: {e.Message}";
                return false;
            }
        }

        // ── type resolution ──────────────────────────────────────────────────

        private static readonly Dictionary<string, Il2CppSystem.Type> TypeCache = new();

        /// <summary>
        /// An il2cpp Type from its full name.
        ///
        /// Plain Type.GetType works for every action type measured, so it is tried
        /// first; the AppDomain walk is the fallback that also succeeds and costs
        /// only the first lookup per type. Both were verified against
        /// HutongGames.PlayMaker.Actions.PmtSpawn, which lives in Assembly-CSharp
        /// despite its PlayMaker namespace - a reminder that guessing the assembly
        /// from the namespace would be wrong.
        /// </summary>
        public static Il2CppSystem.Type ResolveType(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return null;
            if (TypeCache.TryGetValue(fullName, out var hit)) return hit;

            var found = Il2CppSystem.Type.GetType(fullName);
            if (found == null)
            {
                var assemblies = Il2CppSystem.AppDomain.CurrentDomain.GetAssemblies();
                for (var i = 0; i < assemblies.Length && found == null; i++)
                    if (assemblies[i] != null) found = assemblies[i].GetType(fullName);
            }

            TypeCache[fullName] = found;
            return found;
        }

        // ── JSON helpers ─────────────────────────────────────────────────────

        private static string Text(JsonElement el, string name)
            => el.ValueKind == JsonValueKind.Object
               && el.TryGetProperty(name, out var v)
               && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;

        private static int Int(JsonElement el, string name)
            => el.ValueKind == JsonValueKind.Object
               && el.TryGetProperty(name, out var v)
               && v.ValueKind == JsonValueKind.Number
                ? v.GetInt32() : 0;

        private static float Flt(JsonElement el, string name)
            => el.ValueKind == JsonValueKind.Object
               && el.TryGetProperty(name, out var v)
               && v.ValueKind == JsonValueKind.Number
                ? v.GetSingle() : 0f;

        private static bool Flag(JsonElement el, string name)
            => el.ValueKind == JsonValueKind.Object
               && el.TryGetProperty(name, out var v)
               && v.ValueKind == JsonValueKind.True;
    }
}

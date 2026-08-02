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
        public int States { get; internal set; }
        public int Actions { get; internal set; }
        public int Params { get; internal set; }

        public override string ToString()
            => Ok
                ? $"imported '{Component.FsmName}': {States} state(s), {Actions} action(s), {Params} param(s)"
                : $"import FAILED with {Problems.Count} problem(s)"
                  + (Problems.Count > 0 ? ": " + Problems[0] : "");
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
    ///   4  ATTACH - Fsm.Init runs here and clears actions[]
    ///   5  install actions and resolve their parameters   <- must be after 4
    ///   6  SaveActions, or the next Init throws step 5 away
    ///   7  read back and verify
    ///
    /// Steps 4-6 are the ordering trap that has appeared in every phase of this
    /// work. The importer is the one place it must be impossible to get wrong.
    ///
    /// ── PARTIAL IMPORTS ARE WORSE THAN NONE ───────────────────────────────
    ///
    /// A half-built FSM looks installed and misbehaves. On any failure after the
    /// component exists, it is destroyed - the caller gets nothing and a list of
    /// reasons, rather than something that will fail later somewhere else.
    ///
    /// The parser is System.Text.Json rather than another hand-rolled thing: the
    /// writer was hand-rolled for output determinism, which is not a concern when
    /// reading, and parsers are where subtle bugs live.
    /// </summary>
    public static class FsmImport
    {
        public static FsmImportResult FromJson(string json, GameObject host, string nameOverride = null)
        {
            var result = new FsmImportResult();

            if (string.IsNullOrEmpty(json)) { result.Problems.Add("json is empty"); return result; }
            if (host == null)               { result.Problems.Add("host is null");  return result; }

            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch (System.Exception e) { result.Problems.Add("not valid JSON: " + e.Message); return result; }

            using (doc)
            {
                var root = doc.RootElement;
                var owner = host.transform;

                // ── 1. Fsm and every state, by name ──────────────────────────
                var fsm = new Fsm();
                fsm.name = nameOverride ?? Text(root, "name") ?? "FSM";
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

                // ── 4. ATTACH. Init runs here and clears actions[]. ──────────
                var component = host.AddComponent<PlayMakerFSM>();
                component.Fsm = fsm;
                result.Component = component;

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

                // ── 7. verify, and tear down rather than ship something broken ──
                if (result.Problems.Count > 0)
                {
                    Object.DestroyImmediate(component);
                    result.Component = null;
                    Plugin.Logger?.LogError(
                        $"FsmImport: refused to install '{fsm.name}' - {result.Problems.Count} problem(s). " +
                        "A half-built FSM looks installed and misbehaves, so nothing was left behind.");
                }

                return result;
            }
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
            // Arrays and the rare composites are not rebuilt yet. Reported, so a
            // partially-supported import fails loudly rather than producing an FSM
            // that is quietly missing a branch.
            if (field.IsArray)
            {
                result.Problems.Add($"{typeName}.{field.Name}: array parameters not yet rebuilt");
                return;
            }

            var value = BuildWrapper(field, spec, owner, typeName, result);
            if (value == null) return;

            if (!FsmReflect.TryWriteRaw(action, field, value, out var failure))
                result.Problems.Add($"{typeName}.{field.Name}: {failure}");
        }

        private static Il2CppSystem.Object BuildWrapper(FsmParam field, JsonElement spec, Transform owner,
                                                        string typeName, FsmImportResult result)
        {
            // A "var" key means this parameter REFERENCES an FSM variable. It must be
            // rebuilt as a reference, not as whatever value that variable currently
            // holds - one parameter in five is bound, so getting this wrong would
            // freeze a fifth of the machine.
            var boundTo = Text(spec, "var");

            switch (field.Kind)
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

                    var encoded = Text(spec, "ref");
                    if (encoded == null) return x;          // legitimately unset

                    if (FsmRef.TryResolve(encoded, owner, out var o, out var problem))
                        x.Value = o == null ? null : o.TryCast<GameObject>();
                    else
                        result.Problems.Add($"{typeName}.{field.Name}: {problem}");
                    return x;
                }

                case FsmParamKind.FsmEvent:
                {
                    var n = Text(spec, "event");
                    return string.IsNullOrEmpty(n) ? null : (Il2CppSystem.Object)(FsmEvent.GetFsmEvent(n) ?? new FsmEvent(n));
                }

                case FsmParamKind.RawBool:   return Flag(spec, "value");
                case FsmParamKind.RawInt:    return Int(spec, "value");
                case FsmParamKind.RawFloat:  return Flt(spec, "value");
                case FsmParamKind.RawString: return (Il2CppSystem.String)(Text(spec, "value") ?? "");

                default:
                    result.Problems.Add(
                        $"{typeName}.{field.Name}: rebuilding {field.Kind} is not implemented");
                    return null;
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

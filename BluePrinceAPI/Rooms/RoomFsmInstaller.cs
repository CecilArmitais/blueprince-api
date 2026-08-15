using System.Collections.Generic;
using System.Text.Json;
using UnityEngine;
using BluePrinceAPI.FsmTools;

namespace BluePrinceAPI
{
    /// <summary>
    /// Installs a room's PlayMaker FSMs and ArrayList proxies onto the prefab the
    /// builder just constructed.
    ///
    /// ── WHY THESE TWO ARE NOT SHIPPED THE SAME WAY ───────────────────────────
    ///
    /// An FSM ships as a TextAsset because the format is ours and a TextAsset is a
    /// type the game already has - unlike a custom MonoBehaviour, which would make
    /// every prefab referencing it unloadable.
    ///
    /// A proxy cannot ship at all. `PlayMakerArrayListProxy` does not exist in an
    /// authoring project, and a GameObject list points at objects that only exist
    /// once the game is running. So its document NAMES its contents and they are
    /// resolved live, through the same reference encoding the FSM format uses.
    ///
    /// ── ORDER ────────────────────────────────────────────────────────────────
    ///
    /// Proxies first. An FSM resolves `referenceTwo` by string at RUNTIME, so this
    /// is not strictly required - but it means the room is never briefly in a state
    /// where a rig could run against a proxy that is not there yet.
    ///
    /// FSMs go in as ONE BATCH. They reference each other through
    /// `FsmEventTarget.fsmComponent`, and an unresolved reference is a problem
    /// rather than a null, so installing them one at a time fails in any order.
    /// The batch also rolls back as a unit.
    ///
    /// ── FAILURE IS FATAL TO THE ROOM ─────────────────────────────────────────
    ///
    /// Any problem refuses the whole room rather than registering a half-wired one.
    /// A room whose rig silently does nothing is the most expensive failure in this
    /// domain - it looks drafted, looks healthy, and yields nothing - so shipping
    /// one is worse than refusing to load it. Consistent with the rest of the
    /// project: a v1 manifest is refused rather than migrated, and the FSM importer
    /// tears down rather than leaving something broken behind.
    /// </summary>
    internal static class RoomFsmInstaller
    {
        /// <summary>
        /// Install everything the definition asks for. Returns false if anything
        /// failed, in which case the caller must not register the room.
        ///
        /// ── WHY THIS RUNS TWICE, ON DIFFERENT TRIGGERS ───────────────────────────
        ///
        /// The two kinds of target have different lifetimes, and one pass cannot serve
        /// both:
        ///
        ///   INTERNAL  onto the room's own prefab, which lives under a DontDestroyOnLoad
        ///             holder and therefore survives every day transition. Installing
        ///             once per PROCESS is correct - and re-installing would double it.
        ///
        ///   EXTERNAL  onto an object the room does not own. Most of the game is
        ///             destroyed and rebuilt on every scene load - everything under
        ///             `__SYSTEM` is - so an FSM put there on day one is simply GONE on
        ///             day two, and nothing would notice.
        ///
        /// So external entries are installed from the PER-SCENE apply pass instead, which
        /// is the same pass that rebuilds the engine and rejoins the pools.
        ///
        /// > **This was wrong until 2026-08-13, and the test hid it.** Both kinds went in
        /// > once, at registration, on the reasoning that "registration re-runs every day".
        /// > It does not: the pool re-application does, and room building does not. The
        /// > first external target was tested against the API's own DDOL holder, which is
        /// > the one object in the game that survives - so it passed while every other
        /// > target would have silently stopped working after a day.
        /// </summary>
        public static bool Install(GameObject prefab, RoomDefinition def, bool externalPass = false)
        {
            if (prefab == null || def == null) return true;

            var wantFsms   = def.Fsms      != null && def.Fsms.Count      > 0;
            var wantProxies = def.ArrayLists != null && def.ArrayLists.Count > 0;
            if (!wantFsms && !wantProxies) return true;   // the ordinary room

            // COLLECTED, THEN REPORTED - both halves, through Refuse.
            //
            // The proxy path used to log each failure from wherever it happened and the
            // FSM path only half-collected, so a room author got two message formats for
            // the same class of mistake and this method could not say WHAT had failed,
            // only that something had. Every message still reads as it did; what changed
            // is its destination and its prefix.
            var problems = new List<string>();

            // ── proxies ──────────────────────────────────────────────────────
            if (wantProxies)
                for (var i = 0; i < def.ArrayLists.Count; i++)
                {
                    if (IsExternal(def.ArrayLists[i].Target) != externalPass) continue;
                    if (!InstallProxy(prefab, def, def.ArrayLists[i], i, problems))
                        return Refuse(def, "a proxy document was refused.", problems);
                }

            if (!wantFsms) return true;

            // ── FSMs, as one batch ───────────────────────────────────────────
            var items = new List<FsmImportItem>();

            // Document names PARALLEL TO `items`, not to def.Fsms. The two diverge as soon
            // as the pass filters, and indexing the wrong one makes every problem message
            // name a document that was not the one that failed.
            var itemNames = new List<string>();
            for (var i = 0; i < def.Fsms.Count; i++)
            {
                var spec = def.Fsms[i];
                if (spec == null || string.IsNullOrWhiteSpace(spec.Document))
                {
                    problems.Add($"[fsms[{i}]] has no document name.");
                    return Refuse(def, "an FSM document was refused.", problems);
                }

                if (IsExternal(spec.Target) != externalPass) continue;

                var host = Resolve(prefab, spec.Target, out var why);
                if (host == null)
                {
                    problems.Add($"[{spec.Document}] target '{spec.Target}' - {why}");
                    return Refuse(def, "an FSM document was refused.", problems);
                }

                var json = BundleLoader.FindText(spec.Document, def.SourceBundle);
                if (string.IsNullOrEmpty(json))
                {
                    problems.Add(
                        $"[{spec.Document}] names a TextAsset that is not in the bundle. " +
                        $"Available: [{string.Join(", ", BundleLoader.TextAssetNames())}]");
                    return Refuse(def, "an FSM document was refused.", problems);
                }

                // AN EXTERNAL HOST IS NOT OURS, so installing onto it has to be idempotent.
                //
                // This pass runs on EVERY scene load, because most external hosts are
                // rebuilt then and would otherwise lose the FSM after one day. The ones
                // that are NOT rebuilt are the problem this line solves: a
                // DontDestroyOnLoad object comes through the reload still carrying
                // yesterday's copy, and without this it would gain another every day.
                //
                // Same-NAMED rather than same-anything: the name is what the document
                // declares and what another FSM would address it by, so it is the identity
                // that matters. Removing it before the batch means pass 1 reserves a fresh
                // component rather than finding two.
                if (externalPass) RemoveExisting(host, json, def.Id);

                items.Add(new FsmImportItem(json, host));
                itemNames.Add(spec.Document);
            }

            // Nothing of this kind in this room - the common case for the external pass,
            // which runs for every room on every scene load.
            if (items.Count == 0) return true;

            var batch = FsmImport.FromJsonBatch(items);
            if (!batch.Ok)
            {
                for (var i = 0; i < batch.Results.Count; i++)
                    for (var k = 0; k < batch.Results[i].Problems.Count; k++)
                        problems.Add($"[{itemNames[i]}] {batch.Results[i].Problems[k]}");
                return Refuse(def, $"{items.Count} FSM document(s) refused - {batch}", problems);
            }

            // Notes are things the importer CHANGED. Never silent, never fatal.
            for (var i = 0; i < batch.Results.Count; i++)
                for (var k = 0; k < batch.Results[i].Notes.Count; k++)
                    Plugin.Logger?.LogWarning(
                        $"room '{def.Id}' [{itemNames[i]}] {batch.Results[i].Notes[k]}");

            Plugin.Logger?.LogInfo(
                $"room '{def.Id}': installed {items.Count} {(externalPass ? "EXTERNAL " : "")}FSM(s) - {batch}");
            return true;
        }

        /// <summary>
        /// The ONE place this installer reports a refusal, for either half.
        ///
        /// A headline naming the room, then one indented line per problem, each already
        /// carrying its own `[document]` label. The label is what makes a failure
        /// attributable: a room can ship a dozen documents and "something did not
        /// install" sends the author through all of them.
        /// </summary>
        private static bool Refuse(RoomDefinition def, string headline, List<string> problems)
        {
            Plugin.Logger?.LogError($"room '{def.Id}': {headline}");
            for (var k = 0; k < problems.Count; k++)
                Plugin.Logger?.LogError($"   {problems[k]}");
            return false;
        }

        // ── proxies ──────────────────────────────────────────────────────────

        private static bool InstallProxy(GameObject prefab, RoomDefinition def,
                                         ArrayListDefinition spec, int index,
                                         List<string> problems)
        {
            if (spec == null || string.IsNullOrWhiteSpace(spec.Document))
            {
                problems.Add($"[arrayLists[{index}]] has no document name.");
                return false;
            }

            var host = Resolve(prefab, spec.Target, out var why);
            if (host == null)
            {
                problems.Add($"[{spec.Document}] target '{spec.Target}' - {why}");
                return false;
            }

            var json = BundleLoader.FindText(spec.Document, def.SourceBundle);
            if (string.IsNullOrEmpty(json))
            {
                problems.Add($"[{spec.Document}] names a TextAsset that is not in the bundle.");
                return false;
            }

            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch (System.Exception e)
            {
                problems.Add($"[{spec.Document}] is not valid JSON - {e.Message}");
                return false;
            }

            using (doc)
            {
                var root = doc.RootElement;
                var referenceName = Text(root, "referenceName");
                if (string.IsNullOrWhiteSpace(referenceName))
                {
                    problems.Add(
                        $"[{spec.Document}] has no referenceName. FSMs address a proxy by that " +
                        "name, so one without it can never be found.");
                    return false;
                }

                var typeName = Text(root, "preFillType") ?? "GameObject";
                PlayMakerArrayListProxy.VariableEnum kind;
                if (!System.Enum.TryParse(typeName, false, out kind))
                {
                    problems.Add(
                        $"[{spec.Document}] asks for preFillType '{typeName}', " +
                        "which is not one of ArrayMaker's fifteen. Note that `Object` and `Key` " +
                        "have prefill FIELDS but no enum member, so they cannot be selected at " +
                        "all - measured on this build.");
                    return false;
                }

                // Replace rather than stack: re-running a build should not double a
                // room's candidate list, and a duplicate referenceName is ambiguous.
                var existing = host.GetComponents<PlayMakerArrayListProxy>();
                for (var i = 0; i < existing.Length; i++)
                    if (existing[i] != null && existing[i].referenceName == referenceName)
                        Object.DestroyImmediate(existing[i]);

                var proxy = host.AddComponent<PlayMakerArrayListProxy>();
                proxy.referenceName = referenceName;
                proxy.preFillType = kind;

                var count = 0;
                if (!Fill(proxy, kind, root, host, spec.Document, problems, out count)) return false;
                proxy.preFillCount = count;

                Plugin.Logger?.LogInfo(
                    $"room '{def.Id}': proxy '{referenceName}' ({kind}) on " +
                    $"'{TransformPath.RelativeTo(host.transform, prefab.transform)}' with {count} entr(ies).");
                return true;
            }
        }

        // ── proxy contents ───────────────────────────────────────────────────

        /// <summary>
        /// Build the typed prefill list a proxy's `preFillType` selects, and assign it.
        ///
        /// ── THE ONE DISTINCTION THAT MATTERS ─────────────────────────────────────
        ///
        /// Fifteen types split into two kinds, and they are authored differently:
        ///
        ///   REFERENCES  GameObject · Material · Texture · AudioClip · Sprite
        ///               The entry NAMES something that exists only once the game runs,
        ///               so it is an `FsmRef` encoding - `pool:Pickup/KEY A` - resolved
        ///               here. A Unity project cannot hold these at all, which is why
        ///               proxies never shipped as components in the first place.
        ///
        ///   LITERALS    Int · Float · String · Bool · Vector3 · Vector2 · Rect ·
        ///               Quaternion · Color · Byte
        ///               The entry IS the value. Nothing to resolve, nothing to fail.
        ///
        /// So an item is `{"ref": "..."}` or `{"value": ...}`, and which one is decided
        /// by the list's type rather than by inspecting the item.
        ///
        /// Composite literals are ARRAYS in source order - Vector2 [x,y], Vector3 [x,y,z],
        /// Quaternion [x,y,z,w], Rect [x,y,width,height], Color [r,g,b,a] - because a
        /// four-number array cannot be silently misread the way {"x":..,"y":..} can when a
        /// key is missing.
        ///
        /// ── COVERAGE, STATED RATHER THAN CLAIMED ─────────────────────────────────
        ///
        /// Six of the fifteen have a non-empty subject in this game and are therefore the
        /// only ones exercised by real content: GameObject (344), String (165), Bool (17),
        /// Int (15), Vector3 (3), Texture (3). The other nine - Float, Vector2, Rect,
        /// Quaternion, Color, Byte, Material, AudioClip, Sprite - are implemented but
        /// UNTESTED against anything the game ships. They are one-liners, which is why they
        /// are here at all; that is not the same as knowing they work.
        ///
        /// An EMPTY list is legal and common - 199 of 746 proxies carry no prefill at all
        /// and are filled entirely at runtime.
        /// </summary>
        private static bool Fill(PlayMakerArrayListProxy proxy,
                                 PlayMakerArrayListProxy.VariableEnum kind,
                                 JsonElement root, GameObject host,
                                 string document, List<string> problems, out int count)
        {
            count = 0;

            var items = new List<JsonElement>();
            if (root.TryGetProperty("items", out var itemsEl)
                && itemsEl.ValueKind == JsonValueKind.Array)
                foreach (var item in itemsEl.EnumerateArray()) items.Add(item);

            var where = $"[{document}]";

            switch (kind)
            {
                // ── references ───────────────────────────────────────────────
                case PlayMakerArrayListProxy.VariableEnum.GameObject:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<GameObject>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Reference(items[i], i, host, where, problems, out var o)) return false;
                        list.Add(o == null ? null : o.TryCast<GameObject>());
                    }
                    proxy.preFillGameObjectList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Material:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<Material>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Reference(items[i], i, host, where, problems, out var o)) return false;
                        list.Add(o == null ? null : o.TryCast<Material>());
                    }
                    proxy.preFillMaterialList = list;
                    break;
                }
                // Texture2D, NOT Texture - the field is typed to the concrete class even
                // though the enum member is called Texture. A `uobj:UnityEngine.Texture2D:x`
                // ref is therefore the only form that can land here.
                case PlayMakerArrayListProxy.VariableEnum.Texture:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<Texture2D>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Reference(items[i], i, host, where, problems, out var o)) return false;
                        list.Add(o == null ? null : o.TryCast<Texture2D>());
                    }
                    proxy.preFillTextureList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.AudioClip:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<AudioClip>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Reference(items[i], i, host, where, problems, out var o)) return false;
                        list.Add(o == null ? null : o.TryCast<AudioClip>());
                    }
                    proxy.preFillAudioClipList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Sprite:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<Sprite>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Reference(items[i], i, host, where, problems, out var o)) return false;
                        list.Add(o == null ? null : o.TryCast<Sprite>());
                    }
                    proxy.preFillSpriteList = list;
                    break;
                }

                // ── literals ─────────────────────────────────────────────────
                case PlayMakerArrayListProxy.VariableEnum.String:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<string>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Value(items[i], i, where, problems, out var v)) return false;
                        list.Add(v.ValueKind == JsonValueKind.Null ? null : v.GetString());
                    }
                    proxy.preFillStringList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Int:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<int>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Number(items[i], i, where, 1, problems, out var n)) return false;
                        list.Add((int)n[0]);
                    }
                    proxy.preFillIntList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Byte:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<byte>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Number(items[i], i, where, 1, problems, out var n)) return false;
                        list.Add((byte)n[0]);
                    }
                    proxy.preFillByteList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Float:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<float>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Number(items[i], i, where, 1, problems, out var n)) return false;
                        list.Add(n[0]);
                    }
                    proxy.preFillFloatList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Bool:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<bool>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Value(items[i], i, where, problems, out var v)) return false;
                        if (v.ValueKind != JsonValueKind.True && v.ValueKind != JsonValueKind.False)
                        {
                            problems.Add($"{where} items[{i}] must be true or false.");
                            return false;
                        }
                        list.Add(v.GetBoolean());
                    }
                    proxy.preFillBoolList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Vector2:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<Vector2>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Number(items[i], i, where, 2, problems, out var n)) return false;
                        list.Add(new Vector2(n[0], n[1]));
                    }
                    proxy.preFillVector2List = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Vector3:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<Vector3>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Number(items[i], i, where, 3, problems, out var n)) return false;
                        list.Add(new Vector3(n[0], n[1], n[2]));
                    }
                    proxy.preFillVector3List = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Quaternion:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<Quaternion>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Number(items[i], i, where, 4, problems, out var n)) return false;
                        list.Add(new Quaternion(n[0], n[1], n[2], n[3]));
                    }
                    proxy.preFillQuaternionList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Rect:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<Rect>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Number(items[i], i, where, 4, problems, out var n)) return false;
                        list.Add(new Rect(n[0], n[1], n[2], n[3]));
                    }
                    proxy.preFillRectList = list;
                    break;
                }
                case PlayMakerArrayListProxy.VariableEnum.Color:
                {
                    var list = new Il2CppSystem.Collections.Generic.List<Color>();
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (!Number(items[i], i, where, 4, problems, out var n)) return false;
                        list.Add(new Color(n[0], n[1], n[2], n[3]));
                    }
                    proxy.preFillColorList = list;
                    break;
                }

                default:
                    problems.Add(
                        $"{where} preFillType '{kind}' is not implemented. This is a gap in " +
                        "the loader rather than a bad document.");
                    return false;
            }

            count = items.Count;
            return true;
        }

        /// <summary>One `{"ref": "..."}` entry, resolved. Never silently null.</summary>
        private static bool Reference(JsonElement item, int i, GameObject host, string where,
                                      List<string> problems, out Object resolved)
        {
            resolved = null;

            var encoded = Text(item, "ref");
            if (string.IsNullOrEmpty(encoded))
            {
                problems.Add(
                    $"{where} items[{i}] has no 'ref'. This list holds references, so every " +
                    "entry must name what it points at.");
                return false;
            }

            if (!FsmRef.TryResolve(encoded, host.transform, out resolved, out var problem))
            {
                problems.Add($"{where} items[{i}] '{encoded}' - {problem}");
                return false;
            }
            return true;
        }

        /// <summary>One `{"value": ...}` entry, unwrapped.</summary>
        private static bool Value(JsonElement item, int i, string where,
                                  List<string> problems, out JsonElement value)
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("value", out value))
                return true;

            // A bare literal is accepted too - ["a","b"] reads better than
            // [{"value":"a"},{"value":"b"}] and cannot be ambiguous, since a list of
            // literals never carries refs.
            if (item.ValueKind != JsonValueKind.Object) { value = item; return true; }

            value = default;
            problems.Add(
                $"{where} items[{i}] has no 'value'. This list holds literals, not references.");
            return false;
        }

        /// <summary>
        /// <paramref name="arity"/> numbers out of one entry: a bare number when arity is 1,
        /// an array otherwise. The count is checked because a short array would otherwise
        /// read as zeros and place something at the origin with no complaint.
        /// </summary>
        private static bool Number(JsonElement item, int i, string where, int arity,
                                   List<string> problems, out float[] n)
        {
            n = new float[arity];

            if (!Value(item, i, where, problems, out var v)) return false;

            if (arity == 1)
            {
                if (v.ValueKind != JsonValueKind.Number)
                {
                    problems.Add($"{where} items[{i}] must be a number.");
                    return false;
                }
                n[0] = (float)v.GetDouble();
                return true;
            }

            if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != arity)
            {
                problems.Add(
                    $"{where} items[{i}] must be an array of {arity} numbers, in order.");
                return false;
            }

            var k = 0;
            foreach (var e in v.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Number)
                {
                    problems.Add($"{where} items[{i}][{k}] must be a number.");
                    return false;
                }
                n[k++] = (float)e.GetDouble();
            }
            return true;
        }

        // ── external targets ─────────────────────────────────────────────────

        /// <summary>
        /// Does this target name something outside the room?
        ///
        /// By PREFIX only. A relative path inside the room cannot start with one of these
        /// - they are the FSM format's reference schemes - so the test is exact rather than
        /// heuristic, and every document written before external targets existed keeps its
        /// original meaning.
        ///
        /// `owner` is deliberately NOT accepted. It means "the FSM's own GameObject", and
        /// at this point there is no FSM yet - only a host being chosen for one.
        /// </summary>
        private static bool IsExternal(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return false;
            var t = target.Trim();
            return t.StartsWith("asset:") || t.StartsWith("pool:") || t.StartsWith("uobj:");
        }

        /// <summary>
        /// Remove any FSM already on <paramref name="host"/> that this document would be a
        /// second copy of, matched by the name the document declares.
        ///
        /// Only ever called for EXTERNAL hosts. A room's own objects come back fresh with
        /// the prefab, so there is nothing to collide with; an object outside the room may
        /// have survived the day transition carrying yesterday's install.
        ///
        /// A document whose name cannot be read is left alone rather than guessed at: the
        /// import will refuse it a moment later with a better message than anything this
        /// could produce, and destroying components on an object we do not own, on a guess,
        /// is the wrong side to err on.
        /// </summary>
        private static void RemoveExisting(GameObject host, string json, string roomId)
        {
            string name = null;
            try
            {
                using (var doc = JsonDocument.Parse(json))
                    name = Text(doc.RootElement, "name");
            }
            catch (System.Exception) { return; }

            if (string.IsNullOrEmpty(name)) return;

            var existing = host.GetComponents<PlayMakerFSM>();
            var removed = 0;
            for (var i = 0; i < existing.Length; i++)
            {
                if (existing[i] == null) continue;
                if (existing[i].FsmName != name) continue;
                Object.DestroyImmediate(existing[i]);
                removed++;
            }

            if (removed > 0)
                Plugin.Logger?.LogInfo(
                    $"room '{roomId}': replaced {removed} existing FSM(s) named '{name}' on an " +
                    "external target. Expected on a day transition - the object outlived the " +
                    "room, so yesterday's copy is still on it.");
        }

        // ── target resolution ────────────────────────────────────────────────

        /// <summary>
        /// Where a target lands.
        ///
        ///   EMPTY  -> the room root this API builds. THE GAME SENDS EVENTS HERE:
        ///             `Begin` is delivered to the room object with sendToChildren
        ///             FALSE, so an FSM that needs to hear it must be on this object
        ///             and nowhere else.
        ///   "."    -> the same object. Kept as a synonym so documents written
        ///             against the old shell layout still resolve.
        ///   A PATH -> resolved from the room root, which IS the author's own root.
        ///
        /// The shell wrapper is gone as of 2026-08-03, and this is the collapse the
        /// comment here used to anticipate: one root, empty means it, a path is relative
        /// to it. Nothing an author wrote had to change, which was the point of splitting
        /// EMPTY from "." in the first place.
        ///
        ///   A PREFIXED REF -> somewhere OUTSIDE the room entirely, through `FsmRef`.
        ///
        /// The prefix is what separates the two, and it is why this stayed backward
        /// compatible: a bare relative path can never begin with `asset:`, `pool:` or
        /// `uobj:`, so every document written before external targets existed still means
        /// exactly what it meant. The schemes are the ones the FSM format already uses,
        /// reusing that resolver rather than inventing a second way to name an object.
        ///
        /// **This is the one place the API will touch something the room does not own.**
        /// An FSM on a `__SYSTEM` object can break the game rather than one room, and it
        /// ships in someone's mod. That is a deliberate bargain - the alternative is that
        /// a competent author cannot reach outside the room at all - and the installer's
        /// job is to make the failure loud rather than to prevent the capability.
        /// </summary>
        private static GameObject Resolve(GameObject prefab, string target, out string why)
        {
            why = null;

            if (IsExternal(target))
            {
                Object resolved;
                string problem;
                if (!FsmRef.TryResolve(target.Trim(), prefab.transform, out resolved, out problem))
                { why = problem; return null; }

                var go = resolved == null ? null : resolved.TryCast<GameObject>();
                if (go == null)
                {
                    why = "that reference resolved to something that is not a GameObject";
                    return null;
                }
                return go;
            }

            // The room as the GAME sees it - the object it addresses by name.
            if (string.IsNullOrWhiteSpace(target)) return prefab;

            // "." meant the authored root back when it arrived as a child named
            // "Shell". The prefab IS the authored root now, so both spellings land here.
            if (target == ".") return prefab;

            var current = prefab.transform;
            var parts = target.Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i].Trim();
                if (part.Length == 0 || part == ".") continue;

                var next = current.Find(part);
                if (next == null)
                {
                    var where = current.gameObject == prefab
                        ? "the room root you authored"
                        : $"'{TransformPath.RelativeTo(current, prefab.transform)}'";
                    why = $"no child '{part}' under {where}";
                    return null;
                }
                current = next;
            }
            return current.gameObject;
        }


        private static string Text(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object
               && e.TryGetProperty(name, out var v)
               && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;
    }
}

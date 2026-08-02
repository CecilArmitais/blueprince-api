using System.Collections.Generic;
using System.Text.Json;
using UnityEngine;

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
    public static class RoomFsmInstaller
    {
        /// <summary>
        /// Install everything the definition asks for. Returns false if anything
        /// failed, in which case the caller must not register the room.
        /// </summary>
        public static bool Install(GameObject prefab, RoomDefinition def)
        {
            if (prefab == null || def == null) return true;

            var wantFsms   = def.Fsms      != null && def.Fsms.Count      > 0;
            var wantProxies = def.ArrayLists != null && def.ArrayLists.Count > 0;
            if (!wantFsms && !wantProxies) return true;   // the ordinary room

            // ── proxies ──────────────────────────────────────────────────────
            if (wantProxies)
                for (var i = 0; i < def.ArrayLists.Count; i++)
                    if (!InstallProxy(prefab, def, def.ArrayLists[i], i))
                        return false;

            if (!wantFsms) return true;

            // ── FSMs, as one batch ───────────────────────────────────────────
            var items = new List<FsmImportItem>();
            for (var i = 0; i < def.Fsms.Count; i++)
            {
                var spec = def.Fsms[i];
                if (spec == null || string.IsNullOrWhiteSpace(spec.Document))
                {
                    Plugin.Logger?.LogError(
                        $"room '{def.Id}': fsms[{i}] has no document name.");
                    return false;
                }

                var host = Resolve(prefab, spec.Target, out var why);
                if (host == null)
                {
                    Plugin.Logger?.LogError(
                        $"room '{def.Id}': fsms[{i}] ('{spec.Document}') target '{spec.Target}' - {why}");
                    return false;
                }

                var json = BundleLoader.FindText(spec.Document, def.SourceBundle);
                if (string.IsNullOrEmpty(json))
                {
                    Plugin.Logger?.LogError(
                        $"room '{def.Id}': fsms[{i}] names TextAsset '{spec.Document}', which is not " +
                        $"in the bundle. Available: [{string.Join(", ", BundleLoader.TextAssetNames())}]");
                    return false;
                }

                items.Add(new FsmImportItem(json, host));
            }

            var batch = FsmImport.FromJsonBatch(items);
            if (!batch.Ok)
            {
                Plugin.Logger?.LogError(
                    $"room '{def.Id}': {def.Fsms.Count} FSM document(s) refused - {batch}");
                for (var i = 0; i < batch.Results.Count; i++)
                    for (var k = 0; k < batch.Results[i].Problems.Count; k++)
                        Plugin.Logger?.LogError(
                            $"   [{def.Fsms[i].Document}] {batch.Results[i].Problems[k]}");
                return false;
            }

            // Notes are things the importer CHANGED. Never silent, never fatal.
            for (var i = 0; i < batch.Results.Count; i++)
                for (var k = 0; k < batch.Results[i].Notes.Count; k++)
                    Plugin.Logger?.LogWarning(
                        $"room '{def.Id}' [{def.Fsms[i].Document}] {batch.Results[i].Notes[k]}");

            Plugin.Logger?.LogInfo(
                $"room '{def.Id}': installed {def.Fsms.Count} FSM(s) - {batch}");
            return true;
        }

        // ── proxies ──────────────────────────────────────────────────────────

        private static bool InstallProxy(GameObject prefab, RoomDefinition def,
                                         ArrayListDefinition spec, int index)
        {
            if (spec == null || string.IsNullOrWhiteSpace(spec.Document))
            {
                Plugin.Logger?.LogError($"room '{def.Id}': arrayLists[{index}] has no document name.");
                return false;
            }

            var host = Resolve(prefab, spec.Target, out var why);
            if (host == null)
            {
                Plugin.Logger?.LogError(
                    $"room '{def.Id}': arrayLists[{index}] ('{spec.Document}') target " +
                    $"'{spec.Target}' - {why}");
                return false;
            }

            var json = BundleLoader.FindText(spec.Document, def.SourceBundle);
            if (string.IsNullOrEmpty(json))
            {
                Plugin.Logger?.LogError(
                    $"room '{def.Id}': arrayLists[{index}] names TextAsset '{spec.Document}', " +
                    $"which is not in the bundle.");
                return false;
            }

            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch (System.Exception e)
            {
                Plugin.Logger?.LogError(
                    $"room '{def.Id}': '{spec.Document}' is not valid JSON - {e.Message}");
                return false;
            }

            using (doc)
            {
                var root = doc.RootElement;
                var referenceName = Text(root, "referenceName");
                if (string.IsNullOrWhiteSpace(referenceName))
                {
                    Plugin.Logger?.LogError(
                        $"room '{def.Id}': '{spec.Document}' has no referenceName. FSMs address a " +
                        "proxy by that name, so one without it can never be found.");
                    return false;
                }

                var typeName = Text(root, "preFillType") ?? "GameObject";
                if (typeName != "GameObject")
                {
                    Plugin.Logger?.LogError(
                        $"room '{def.Id}': '{spec.Document}' asks for preFillType '{typeName}'. " +
                        "Only GameObject is implemented - it is the only kind measured in this " +
                        "game's room rigs. Refusing rather than building an empty list that would " +
                        "look installed and behave as if the room offered nothing.");
                    return false;
                }

                var contents = new Il2CppSystem.Collections.Generic.List<GameObject>();
                if (root.TryGetProperty("items", out var itemsEl)
                    && itemsEl.ValueKind == JsonValueKind.Array)
                {
                    var n = 0;
                    foreach (var item in itemsEl.EnumerateArray())
                    {
                        var encoded = Text(item, "ref");
                        if (string.IsNullOrEmpty(encoded))
                        {
                            Plugin.Logger?.LogError(
                                $"room '{def.Id}': '{spec.Document}' items[{n}] has no 'ref'.");
                            return false;
                        }

                        if (!FsmRef.TryResolve(encoded, host.transform, out var resolved, out var problem))
                        {
                            Plugin.Logger?.LogError(
                                $"room '{def.Id}': '{spec.Document}' items[{n}] '{encoded}' - {problem}");
                            return false;
                        }

                        var go = resolved == null ? null : resolved.TryCast<GameObject>();
                        if (go == null)
                        {
                            Plugin.Logger?.LogError(
                                $"room '{def.Id}': '{spec.Document}' items[{n}] '{encoded}' resolved " +
                                "to something that is not a GameObject.");
                            return false;
                        }

                        contents.Add(go);
                        n++;
                    }
                }

                // Replace rather than stack: re-running a build should not double a
                // room's candidate list, and a duplicate referenceName is ambiguous.
                var existing = host.GetComponents<PlayMakerArrayListProxy>();
                for (var i = 0; i < existing.Length; i++)
                    if (existing[i] != null && existing[i].referenceName == referenceName)
                        Object.DestroyImmediate(existing[i]);

                var proxy = host.AddComponent<PlayMakerArrayListProxy>();
                proxy.referenceName = referenceName;
                proxy.preFillType = PlayMakerArrayListProxy.VariableEnum.GameObject;
                proxy.preFillCount = contents.Count;
                proxy.preFillGameObjectList = contents;

                Plugin.Logger?.LogInfo(
                    $"room '{def.Id}': proxy '{referenceName}' on '{PathOf(prefab, host)}' " +
                    $"with {contents.Count} entr(ies).");
                return true;
            }
        }

        // ── target resolution ────────────────────────────────────────────────

        /// <summary>
        /// Where a target lands.
        ///
        ///   EMPTY  -> the room root this API builds. THE GAME SENDS EVENTS HERE:
        ///             `Begin` is delivered to the room object with sendToChildren
        ///             FALSE, so an FSM that needs to hear it must be on this object
        ///             and nowhere else.
        ///   "."    -> the AUTHORED room root, which currently arrives as a child
        ///             named "Shell".
        ///   A PATH -> resolved inside the authored room. An author's paths are
        ///             relative to their own root, because that is the only hierarchy
        ///             they can see.
        ///
        /// The split looks inconsistent and is deliberate: it matches what these mean
        /// AFTER the shell wrapper goes away. Then there is one root, empty means it,
        /// and a path is relative to it - and nothing an author wrote has to change.
        /// See the ROADMAP entry on collapsing the room hierarchy.
        ///
        /// A room with no shell resolves paths against the root, which is right:
        /// there is no authored hierarchy for them to be relative to.
        /// </summary>
        private static GameObject Resolve(GameObject prefab, string target, out string why)
        {
            why = null;

            // The room as the GAME sees it - the object it addresses by name.
            if (string.IsNullOrWhiteSpace(target)) return prefab;

            var authored = prefab.transform.Find("Shell");
            var origin = authored != null ? authored.gameObject : prefab;

            if (target == ".") return origin;

            var current = origin.transform;
            var parts = target.Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i].Trim();
                if (part.Length == 0 || part == ".") continue;

                var next = current.Find(part);
                if (next == null)
                {
                    var where = current.gameObject == origin
                        ? "the room root you authored"
                        : $"'{PathOf(origin, current.gameObject)}'";
                    why = $"no child '{part}' under {where}";
                    return null;
                }
                current = next;
            }
            return current.gameObject;
        }

        private static string PathOf(GameObject prefab, GameObject go)
        {
            if (go == null) return "<null>";
            if (prefab != null && go == prefab) return ".";
            var path = go.transform.name;
            var p = go.transform.parent;
            var guard = 0;
            while (p != null && guard < 16 && (prefab == null || p.gameObject != prefab))
            { path = p.name + "/" + path; p = p.parent; guard++; }
            return path;
        }

        private static string Text(JsonElement e, string name)
            => e.ValueKind == JsonValueKind.Object
               && e.TryGetProperty(name, out var v)
               && v.ValueKind == JsonValueKind.String
                ? v.GetString() : null;
    }
}

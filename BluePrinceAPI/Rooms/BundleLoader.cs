using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// Loads AssetBundles and caches their contents by asset name.
    ///
    /// WHY THIS IS A STATE MACHINE RATHER THAN A FUNCTION CALL:
    /// most of the AssetBundle API is unusable on this stack, in two distinct
    /// ways, and only a narrow set of calls actually works.
    ///
    /// | call                                    | result                        |
    /// |-----------------------------------------|-------------------------------|
    /// | LoadFromFile / LoadAllAssets / LoadAsset| MissingMethodException on     |
    /// |                                         | ReadOnlySpan.GetPinnableRef   |
    /// | LoadAllAssetsAsync                      | ExecutionEngineException      |
    /// |                                         | "Invalid call to method"      |
    /// | LoadFromFileAsync                       | WORKS                         |
    /// | LoadAssetAsync(name)                    | WORKS                         |
    /// | GetAllAssetNames                        | WORKS                         |
    ///
    /// Note LoadAllAssetsAsync fails DIFFERENTLY from the synchronous calls: the
    /// method exists but is not callable. "It is async so it will work" was
    /// assumed once and shipped once; it is not a safe generalisation.
    ///
    /// So the only viable sequence is:
    ///
    ///     LoadFromFileAsync -> wait -> .assetBundle
    ///         -> GetAllAssetNames
    ///         -> per name: LoadAssetAsync -> wait -> cache by asset.name
    ///
    /// Requests are held in fields. An unreferenced request is silently
    /// abandoned - measured, not theorised: three load attempts were lost that
    /// way before the reference was kept.
    ///
    /// Bundle failures are reported in Unity's Player.log, NOT the BepInEx log,
    /// so this logs its own outcome at every step rather than leaving a silent gap.
    /// </summary>
    public static class BundleLoader
    {
        private sealed class Entry
        {
            public string Path;
            public AssetBundleCreateRequest CreateRequest;
            public AssetBundle Bundle;

            /// <summary>The bundle's OWN name, from AssetBundle.name - the scope
            /// every asset in it is filed under. Taken from the bundle rather
            /// than the file path because the file can be renamed or installed
            /// anywhere, while the name is baked at build time.</summary>
            public string BundleName;

            /// <summary>Asset paths from GetAllAssetNames, walked one at a time.
            /// These are lowercase project paths ("assets/x/y.asset"), NOT the
            /// asset's own name - assets are cached under the loaded object's
            /// name instead.</summary>
            public Il2CppStringArray AssetNames;
            public int NextIndex;
            public AssetBundleRequest AssetRequest;

            public bool Done;
            public string Error;
        }

        private static readonly List<Entry> _entries = new List<Entry>();

        private static readonly Dictionary<string, UnityEngine.Object> _assets =
            new Dictionary<string, UnityEngine.Object>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Meshes cast at CACHE time, not on lookup.
        ///
        /// Casting late does not work: an asset stored as UnityEngine.Object and
        /// cast with TryCast&lt;Mesh&gt;() later returns null, even though
        /// GetIl2CppType().Name on the very same object reports "Mesh". Casting
        /// the fresh AssetBundleRequest.asset immediately does work. Measured -
        /// the first version cached late, logged "cached 'DoorPanel' (Mesh)",
        /// and then reported the same asset as "not a Mesh" on lookup.
        /// </summary>
        private static readonly Dictionary<string, Mesh> _meshes =
            new Dictionary<string, Mesh>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Text assets, cast at cache time for the same reason as
        /// meshes. A room's manifest ships as one of these.</summary>
        private static readonly Dictionary<string, TextAsset> _texts =
            new Dictionary<string, TextAsset>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Textures, same rule again. Draft-card art lives here.</summary>
        private static readonly Dictionary<string, Texture> _textures =
            new Dictionary<string, Texture>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Prefabs. Unlike a Mesh, a prefab carries a whole hierarchy WITH its
        /// transforms, so it is the only way authored layout survives into a
        /// bundle - a mesh has vertices and nothing else.
        /// </summary>
        private static readonly Dictionary<string, GameObject> _prefabs =
            new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);

        private static readonly Dictionary<string, Material> _materials =
            new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);

        /// <summary>True once every requested bundle has finished, successfully
        /// or not. Check <see cref="FailedCount"/> to distinguish.</summary>
        public static bool AllDone
        {
            get
            {
                for (var i = 0; i < _entries.Count; i++)
                    if (!_entries[i].Done) return false;
                return true;
            }
        }

        public static int PendingCount
        {
            get
            {
                var n = 0;
                for (var i = 0; i < _entries.Count; i++)
                    if (!_entries[i].Done) n++;
                return n;
            }
        }

        public static int FailedCount
        {
            get
            {
                var n = 0;
                for (var i = 0; i < _entries.Count; i++)
                    if (_entries[i].Done && _entries[i].Error != null) n++;
                return n;
            }
        }

        /// <summary>Names of every asset cached from every loaded bundle.</summary>
        internal static IReadOnlyCollection<string> LoadedAssetNames => _assets.Keys;

        /// <summary>
        /// Begin loading a bundle. Idempotent by path — asking twice is a no-op,
        /// which matters because loading the same file twice fails outright
        /// ("another AssetBundle with the same files is already loaded").
        ///
        /// Call this as early as possible, ideally from the consumer's Load().
        /// Loading takes frames, and a room registered before its bundle is
        /// ready falls back to placeholder geometry.
        /// </summary>
        public static void Load(string path)
        {
            var log = Plugin.Logger;

            if (string.IsNullOrWhiteSpace(path))
            {
                log?.LogError("BundleLoader.Load: path is empty.");
                return;
            }

            for (var i = 0; i < _entries.Count; i++)
            {
                if (!string.Equals(_entries[i].Path, path, StringComparison.OrdinalIgnoreCase)) continue;
                log?.LogInfo($"bundle '{path}' already requested; ignoring duplicate.");
                return;
            }

            if (!System.IO.File.Exists(path))
            {
                log?.LogError($"bundle '{path}' does not exist. No geometry will be available from it.");
                _entries.Add(new Entry { Path = path, Done = true, Error = "file not found" });
                return;
            }

            var entry = new Entry { Path = path };
            try
            {
                // Async is not a preference here - the synchronous overloads are
                // unreachable on this stack.
                entry.CreateRequest = AssetBundle.LoadFromFileAsync(path);
            }
            catch (Exception ex)
            {
                entry.Done  = true;
                entry.Error = ex.GetType().Name + ": " + ex.Message;
                log?.LogError($"bundle '{path}': LoadFromFileAsync threw - {entry.Error}");
            }

            _entries.Add(entry);
            log?.LogInfo($"bundle '{path}': load started.");
        }

        /// <summary>
        /// Advance every in-flight load. Driven by <see cref="ScenePump"/>;
        /// cheap no-op once everything has settled.
        /// </summary>
        internal static void Pump()
        {
            var log = Plugin.Logger;

            for (var i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                if (e.Done) continue;

                // stage 1 - the bundle itself
                if (e.Bundle == null)
                {
                    if (e.CreateRequest == null || !e.CreateRequest.isDone) continue;

                    e.Bundle = e.CreateRequest.assetBundle;
                    if (e.Bundle == null)
                    {
                        e.Done  = true;
                        e.Error = "assetBundle was null after load";
                        log?.LogError(
                            $"bundle '{e.Path}': loaded to NULL. Check Unity's Player.log - bundle " +
                            "errors are reported there, not here. Most often the same file is " +
                            "already loaded, or it was built for a different target or Unity version.");
                        continue;
                    }

                    // GetAllAssetNames is synchronous and works; LoadAllAssetsAsync
                    // does NOT - it throws ExecutionEngineException "Invalid call to
                    // method". So enumerate the names here and pull each asset
                    // individually with LoadAssetAsync, which is the only asset
                    // loader verified working on this stack.
                    try
                    {
                        e.AssetNames = e.Bundle.GetAllAssetNames();
                    }
                    catch (Exception ex)
                    {
                        e.Done  = true;
                        e.Error = ex.GetType().Name + ": " + ex.Message;
                        log?.LogError($"bundle '{e.Path}': GetAllAssetNames threw - {e.Error}");
                        continue;
                    }

                    e.BundleName = e.Bundle.name;

                    // Two different FILES claiming the same bundle name would
                    // make the namespace ambiguous again, which is the very
                    // thing this scoping exists to prevent. Refuse rather than
                    // let one silently shadow the other.
                    for (var q = 0; q < _entries.Count; q++)
                    {
                        var other = _entries[q];
                        if (other == e || other.BundleName == null) continue;
                        if (!string.Equals(other.BundleName, e.BundleName, StringComparison.OrdinalIgnoreCase)) continue;

                        e.Done  = true;
                        e.Error = "duplicate bundle name";
                        log?.LogError(
                            $"bundle '{e.Path}': its name '{e.BundleName}' is already used by " +
                            $"'{other.Path}'. Bundle names are the namespace for asset lookup, so two " +
                            "bundles cannot share one. Rename it in the authoring project and rebuild.");
                        break;
                    }
                    if (e.Done) continue;

                    var total = e.AssetNames == null ? 0 : e.AssetNames.Length;
                    log?.LogInfo($"bundle '{e.Path}': opened as '{e.BundleName}', {total} asset(s) to read.");
                    if (total == 0) e.Done = true;
                    continue;
                }

                // stage 2 - pull assets one at a time
                if (e.AssetRequest == null)
                {
                    if (e.NextIndex >= e.AssetNames.Length)
                    {
                        e.Done = true;
                        log?.LogInfo($"bundle '{e.Path}': ready, {e.NextIndex} asset(s) read.");
                        continue;
                    }

                    try
                    {
                        e.AssetRequest = e.Bundle.LoadAssetAsync(e.AssetNames[e.NextIndex]);
                    }
                    catch (Exception ex)
                    {
                        log?.LogError(
                            $"bundle '{e.Path}': LoadAssetAsync('{e.AssetNames[e.NextIndex]}') threw - " +
                            ex.GetType().Name + ": " + ex.Message);
                        e.NextIndex++;
                    }
                    continue;
                }

                if (!e.AssetRequest.isDone) continue;

                var asset = e.AssetRequest.asset;
                if (asset == null)
                {
                    log?.LogWarning($"bundle '{e.Path}': '{e.AssetNames[e.NextIndex]}' loaded to null.");
                }
                else if (_assets.ContainsKey(Key(e.BundleName, asset.name)))
                {
                    // Within ONE bundle a repeated name is still ambiguous and
                    // still first-wins. Across bundles it is now legal, because
                    // the key carries the bundle.
                    log?.LogWarning(
                        $"bundle '{e.BundleName}': duplicate asset name '{asset.name}' WITHIN this " +
                        "bundle - keeping the first. Names must be unique inside a bundle.");
                }
                else
                {
                    // Cached under the ASSET's name ("DoorPanel"), not the path
                    // GetAllAssetNames returned ("assets/bundlecontent/doorpanel.asset"),
                    // because the name is what a room definition refers to.
                    // KEEP IT ALIVE. A bundle asset with no references is collected
                    // by Resources.UnloadUnusedAssets, which every scene load runs.
                    // Bundles are loaded at plugin start but rooms are not built
                    // until the gameplay scene, so without this the mesh is always
                    // gone before it can be used: cached during 'Initialize',
                    // unloaded by the time 'Mount Holly Estate' finishes.
                    //
                    // The symptom is confusing - a stored reference that reports
                    // "is not a Mesh", because a collected UnityEngine.Object
                    // compares == null through Unity's operator overload while the
                    // managed wrapper still exists.
                    asset.hideFlags = asset.hideFlags | HideFlags.DontUnloadUnusedAsset;

                    // Keyed "bundleName:assetName". Two mods can now both ship a
                    // 'DoorPanel' without one silently wearing the other's
                    // geometry - the failure this scoping exists to remove.
                    var key = Key(e.BundleName, asset.name);
                    _assets[key] = asset;

                    // Cast NOW, while this is the fresh request result.
                    var mesh = asset.TryCast<Mesh>();
                    if (mesh != null) _meshes[key] = mesh;

                    var text = asset.TryCast<TextAsset>();
                    if (text != null) _texts[key] = text;

                    var texture = asset.TryCast<Texture>();
                    if (texture != null) _textures[key] = texture;

                    var prefab = asset.TryCast<GameObject>();
                    if (prefab != null) _prefabs[key] = prefab;

                    var material = asset.TryCast<Material>();
                    if (material != null) _materials[key] = material;

                    var kind = mesh != null ? "mesh"
                             : text != null ? "text"
                             : texture != null ? "texture"
                             : material != null ? "material"
                             : prefab != null ? "prefab"
                             : "other";
                    log?.LogInfo(
                        $"bundle '{e.BundleName}': cached '{key}' " +
                        $"(il2cpp type {asset.GetIl2CppType().Name}, usable as {kind}, " +
                        $"hideFlags={asset.hideFlags}).");

                    if (material != null) ReportMaterial(material);
                }

                e.NextIndex++;
                e.AssetRequest = null;
            }
        }

        /// <summary>
        /// Say out loud what a bundled material actually arrived as.
        ///
        /// A magenta room is the single most common AssetBundle failure and it
        /// is ambiguous on sight: a pipeline mismatch, a stripped shader variant
        /// and a missing texture all look like "the material is wrong". These
        /// three facts separate them, and they are cheap, so they are logged
        /// unconditionally rather than kept for when something breaks.
        ///
        /// No repair is attempted here. Re-pointing the shader at a game shader
        /// by name would paper over a pipeline mismatch with something that
        /// renders but is not what the author authored - and would destroy the
        /// evidence in the process. If this reports trouble, the fix belongs in
        /// the authoring project.
        /// </summary>
        private static void ReportMaterial(Material material)
        {
            var log = Plugin.Logger;
            var shader = material.shader;

            if (shader == null)
            {
                log?.LogWarning(
                    $"material '{material.name}': shader is NULL. It will render magenta. " +
                    "The shader did not survive the bundle build.");
                return;
            }

            if (!shader.isSupported)
            {
                log?.LogWarning(
                    $"material '{material.name}': shader '{shader.name}' reports isSupported=false, " +
                    "so it will render magenta. Usual cause is a render-pipeline mismatch - " +
                    "the authoring project must be Built-In, like the game.");
                return;
            }

            var tex = material.mainTexture;
            log?.LogInfo(
                $"material '{material.name}': shader '{shader.name}' supported, " +
                $"mainTexture={(tex == null ? "<none>" : tex.name)}, " +
                $"renderQueue={material.renderQueue}.");
        }

        // ==================================================================
        // NAME RESOLUTION
        //
        // Assets are filed as "bundleName:assetName". A room refers to them by
        // bare name, and the bare name is resolved against the room's OWN bundle
        // first. That is what lets two mods each ship a 'DoorPanel' without one
        // silently rendering the other's geometry.
        //
        // A name may also be written qualified ("otherMod:DoorPanel") to borrow
        // deliberately from another bundle.
        // ==================================================================

        internal const char Separator = ':';

        private static string Key(string bundleName, string assetName)
            => (bundleName ?? "?") + Separator + assetName;

        /// <summary>
        /// Resolve a possibly-unqualified asset name against a dictionary.
        ///
        /// Order: explicit qualification, then the caller's own bundle, then a
        /// global search. The global step REFUSES when more than one bundle
        /// offers the name, rather than picking one - an arbitrary pick is the
        /// silent-wrong-asset bug this whole scheme exists to remove, and it
        /// would be indistinguishable from success at the call site.
        /// </summary>
        private static T Resolve<T>(Dictionary<string, T> table, string name, string preferBundle)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(name)) return null;

            // Already qualified: exact, no fallback. If someone names a bundle
            // explicitly they mean that bundle.
            if (name.IndexOf(Separator) >= 0)
                return table.TryGetValue(name, out var exact) && exact != null ? exact : null;

            if (!string.IsNullOrWhiteSpace(preferBundle) &&
                table.TryGetValue(Key(preferBundle, name), out var own) && own != null)
                return own;

            T found = null;
            var matches = 0;
            var where = string.Empty;
            var suffix = Separator + name;

            foreach (var kv in table)
            {
                if (kv.Value == null) continue;
                if (!kv.Key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                matches++;
                found = kv.Value;
                where = where + "'" + kv.Key + "' ";
            }

            if (matches == 1) return found;

            if (matches > 1)
            {
                Plugin.Logger?.LogError(
                    $"asset name '{name}' is ambiguous - {matches} bundles provide it ({where.Trim()}). " +
                    "REFUSING to guess. Qualify it as 'bundleName:" + name + "', or rename one.");
            }
            return null;
        }

        /// <summary>
        /// The bundle NAME a file path was loaded as, or null if that path was
        /// never loaded or has not opened yet.
        ///
        /// Callers queue work by PATH but definitions carry the bundle NAME, so
        /// something has to bridge the two. Without it a per-bundle setting
        /// degrades into a per-batch one - which silently loaded a room inactive
        /// that had been explicitly asked to activate.
        /// </summary>
        internal static string BundleNameForPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            for (var i = 0; i < _entries.Count; i++)
            {
                if (!string.Equals(_entries[i].Path, path, StringComparison.OrdinalIgnoreCase)) continue;
                return _entries[i].BundleName;
            }
            return null;
        }

        /// <summary>Bundle names currently loaded, for diagnostics.</summary>
        internal static List<string> LoadedBundleNames()
        {
            var names = new List<string>();
            for (var i = 0; i < _entries.Count; i++)
                if (_entries[i].BundleName != null) names.Add(_entries[i].BundleName);
            return names;
        }

        /// <summary>Find a cached material by asset name. Null if no bundle
        /// supplied one under that name.</summary>
        public static Material FindMaterial(string assetName, string ownerBundle = null)
        {
            if (string.IsNullOrWhiteSpace(assetName)) return null;
            return Resolve(_materials, assetName, ownerBundle);
        }

        /// <summary>Find a cached mesh by asset name. Null if no bundle
        /// supplied one under that name.</summary>
        public static Mesh FindMesh(string assetName, string ownerBundle = null)
        {
            if (string.IsNullOrWhiteSpace(assetName)) return null;
            var mesh = Resolve(_meshes, assetName, ownerBundle);
            if (mesh == null) return null;

            // A cached-then-collected asset is NOT the same failure as one that
            // was never cached, and they need opposite fixes. Say which.
            if (mesh == null)
            {
                Plugin.Logger?.LogError(
                    $"mesh '{assetName}' was cached but has since been UNLOADED. The asset was " +
                    "collected by Resources.UnloadUnusedAssets, which runs on every scene load. " +
                    "It should carry HideFlags.DontUnloadUnusedAsset.");
                return null;
            }
            return mesh;
        }

        /// <summary>Whether an asset of that name has been cached, regardless of
        /// type. Lets the validator distinguish "missing" from "wrong type".</summary>
        public static bool HasAsset(string assetName)
        {
            return Resolve(_assets, assetName, null) != null;
        }

        /// <summary>
        /// Text of a TextAsset from a loaded bundle, or null. A room's manifest
        /// arrives this way, which is what lets a room ship as a single file.
        /// </summary>
        public static string FindText(string assetName, string ownerBundle = null)
        {
            if (string.IsNullOrWhiteSpace(assetName)) return null;
            var text = Resolve(_texts, assetName, ownerBundle);
            if (text == null) return null;

            if (text == null)
            {
                Plugin.Logger?.LogError(
                    $"text asset '{assetName}' was cached but has since been UNLOADED " +
                    "(collected by Resources.UnloadUnusedAssets). It should carry " +
                    "HideFlags.DontUnloadUnusedAsset.");
                return null;
            }
            return text.text;
        }

        /// <summary>Find a cached texture by asset name. Null if no bundle
        /// supplied one under that name.</summary>
        public static Texture FindTexture(string assetName, string ownerBundle = null)
        {
            if (string.IsNullOrWhiteSpace(assetName)) return null;
            var texture = Resolve(_textures, assetName, ownerBundle);
            if (texture == null) return null;

            if (texture == null)
            {
                Plugin.Logger?.LogError(
                    $"texture '{assetName}' was cached but has since been UNLOADED " +
                    "(collected by Resources.UnloadUnusedAssets). It should carry " +
                    "HideFlags.DontUnloadUnusedAsset.");
                return null;
            }
            return texture;
        }

        /// <summary>Find a cached prefab by asset name. Instantiate it rather
        /// than using it directly - it is an asset, not a scene object.</summary>
        public static GameObject FindPrefab(string assetName, string ownerBundle = null)
        {
            if (string.IsNullOrWhiteSpace(assetName)) return null;
            var prefab = Resolve(_prefabs, assetName, ownerBundle);
            if (prefab == null) return null;

            if (prefab == null)
            {
                Plugin.Logger?.LogError(
                    $"prefab '{assetName}' was cached but has since been UNLOADED " +
                    "(collected by Resources.UnloadUnusedAssets). It should carry " +
                    "HideFlags.DontUnloadUnusedAsset.");
                return null;
            }
            return prefab;
        }

        /// <summary>
        /// Every cached TextAsset name. Lets a consumer discover the manifests in
        /// a bundle rather than having to know their names in advance — the point
        /// of shipping a room as one self-describing file.
        /// </summary>
        internal static List<string> TextAssetNames()
        {
            var names = new List<string>();
            foreach (var kv in _texts) names.Add(kv.Key);
            return names;
        }
    }
}

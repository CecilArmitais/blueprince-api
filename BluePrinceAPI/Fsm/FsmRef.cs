using System.Collections.Generic;
using UnityEngine;

namespace BluePrinceAPI.FsmTools
{
    /// <summary>
    /// Encoding a UnityEngine.Object reference as a stable, resolvable identity.
    ///
    /// ── THE ORDER IS MEASURED, NOT ASSUMED ────────────────────────────────
    ///
    /// A census of 3089 live GameObject references decided this:
    ///
    ///   43%  are NOT scene objects at all - they are prefab ASSETS (DeadEnd1,
    ///        KEY D, COMPASS). A transform path for one of these is not ambiguous,
    ///        it is meaningless.
    ///   ~30% are the owner or a descendant of it.
    ///   ~27% are scene objects elsewhere.
    ///
    /// Targeting a prefab is a normal, expected thing for this game's item pipeline to
    /// do, so it is never warned about; the only thing worth reporting is a reference we
    /// cannot encode at all.
    ///
    /// ── SCENE AND ASSET PATHS ARE ONE SCHEME ──────────────────────────────
    ///
    /// There used to be a separate `abs:` for scene objects. It was removed 2026-08-13
    /// and the format BROKE rather than aliasing - documents carrying it must be
    /// re-exported.
    ///
    /// Both encoded the same absolute path and differed only in which population the
    /// reader searched, and that split disambiguated NOTHING: 375 root-level transforms,
    /// 375 distinct names, zero collisions. What it did carry was a policy gap - the
    /// scene reader took the first match while the asset reader refused on more than one.
    ///
    /// > **Do not restore the claim that this game has no duplicate sibling names.** An
    /// > earlier version of this comment said exactly that. Measured: 1428 parents have
    /// > same-named children, 5108 objects are involved, and it is real content rather
    /// > than tooling - TERRAIN/EAST SECTOR/_CAMPSITE/.../TREE B MASTER (61) names two
    /// > objects. Paths are safe at the ROOT, not everywhere, which is why refusal is
    /// > the policy rather than an edge case.
    ///
    /// ── FORMAT ────────────────────────────────────────────────────────────
    ///
    ///   owner                     the FSM's own GameObject
    ///   pool:Pickup/KEY A         a prefab registered with a PathologicalGames pool
    ///   asset:Root/A/B            any object with a transform, by FULL PATH
    ///   uobj:&lt;Type&gt;:&lt;name&gt;        an asset with NO transform, by type and name
    ///   unresolved:&lt;reason&gt;       encodable identity not found - never silent
    ///
    /// The prefix IS the scheme, so an importer can dispatch on it and fail
    /// precisely rather than guessing which interpretation was meant.
    /// </summary>
    public static class FsmRef
    {
        public const string Unresolved = "unresolved:";

        // instanceID -> "pool:<poolName>/<prefabName>". Built once; the pool
        // registry does not change during a session.
        private static Dictionary<int, string> _poolIndex;

        /// <summary>
        /// Encode a reference. Returns null only when the target itself is null,
        /// which is a legitimate value rather than a failure.
        /// </summary>
        public static string Encode(Object target, Transform owner)
        {
            if (target == null) return null;

            var transform = TransformOf(target);

            // Not a GameObject/Component at all - a Material, Texture, AudioClip.
            //
            // These used to encode as `asset:<name>`, which could never resolve: the
            // `asset:` reader matches a TRANSFORM PATH against Transforms, and these
            // objects have no transform and so cannot appear in that population. It
            // was not a near miss, it was a category error, and it silently disabled
            // 7229 of the 9942 non-null object references in the game - 73%, spread
            // over AudioClip, Material, Mesh, Texture2D, AudioMixer and one game type.
            //
            // A separate scheme rather than a smarter `asset:` reader, because the two
            // resolve against different populations and the prefix is what tells the
            // importer which. The TYPE is carried because resolution needs it -
            // FindObjectsOfTypeAll is per-type - and because it narrows the namespace
            // a name has to be unique within.
            if (transform == null)
            {
                var t = target.GetIl2CppType();
                return "uobj:" + (t == null ? "" : t.FullName) + ":" + (target.name ?? "");
            }

            // STEP 0: scene or asset? This decides the family - pooled prefabs get
            // the pool's own name for them, which is stabler than any path.
            //
            // But an asset still has a HIERARCHY. Emitting only the leaf name here
            // was a plain mistake, from conflating "not in a scene" with "has no
            // path": 37 prefabs each contain a KEY A SPWN and 56 contain a
            // TRUNK SPWN, so the bare name identified nothing and TryResolve
            // correctly refused to guess between them. The path was already known to
            // be sufficient - the ambiguity census found zero same-named siblings
            // anywhere along 1772 target paths - so this reuses it.
            if (!InScene(target))
            {
                var pooled = LookupPool(transform);
                if (pooled != null) return pooled;
                return "asset:" + TransformPath.Absolute(transform);
            }

            if (owner != null && transform.GetInstanceID() == owner.GetInstanceID())
                return "owner";

            // `asset:` FOR SCENE OBJECTS TOO. There used to be a separate `abs:` for
            // these, and the split bought nothing: both encoded the same absolute path,
            // and the only difference was which population the reader searched.
            //
            // Measured before removing it - 375 root-level transforms, 375 distinct
            // names, ZERO collisions - so nothing was being disambiguated by keeping
            // the two populations apart. What the split did buy was a POLICY GAP:
            // `abs:` took the first match and `asset:` refused on more than one, in a
            // codebase whose stated rule is refuse-never-first-wins. A live path with
            // two objects under it (TERRAIN/.../TREE B MASTER (61)) resolved silently
            // to one of them.
            //
            // So one scheme, one finder, one policy. The name that survived is the one
            // that says what it finds rather than how: `asset:` a path, `uobj:` an
            // object with no transform, `pool:` a pool entry.
            return "asset:" + TransformPath.Absolute(transform);
        }

        /// <summary>
        /// Encode a PlayMakerFSM reference: which object, which FSM on it, and which
        /// of several sharing that name.
        ///
        /// The ordinal is emitted ALWAYS, not only when needed. It is needed by 0.12%
        /// of cases - 14 of 11999 objects carry two FSMs with the same name, always
        /// the PlayMaker default 'FSM' - and a conditional field is one more branch
        /// for an importer to get wrong for the sake of one integer.
        /// </summary>
        public static string EncodeComponent(PlayMakerFSM component, Transform owner)
        {
            if (component == null) return null;

            var t = component.transform;
            var objectRef = t == null ? "unresolved:component has no transform"
                                      : Encode(t.gameObject, owner);

            var ordinal = 0;
            if (t != null)
            {
                var siblings = t.GetComponents<PlayMakerFSM>();
                for (var i = 0; i < siblings.Length; i++)
                {
                    if (siblings[i] == null) continue;
                    if (siblings[i].Pointer == component.Pointer) break;
                    if (siblings[i].FsmName == component.FsmName) ordinal++;
                }
            }

            return $"{objectRef}#{component.FsmName}#{ordinal}";
        }

        // ── helpers ──────────────────────────────────────────────────────────

        /// <summary>
        /// The object's transform, or null for assets that are not GameObjects.
        ///
        /// Reached by reflection: GameObject's own members do not bind reliably in
        /// evaluated code, and while this is compiled, keeping one route means the
        /// same helper works when a probe calls it.
        /// </summary>
        private static Transform TransformOf(Object target)
        {
            var asComponent = target.TryCast<Component>();
            if (asComponent != null) return asComponent.transform;

            var asGo = target.TryCast<GameObject>();
            return asGo == null ? null : asGo.transform;
        }

        private static bool InScene(Object target)
        {
            var go = target.TryCast<GameObject>();
            if (go == null)
            {
                var c = target.TryCast<Component>();
                go = c == null ? null : c.gameObject;
            }
            return go != null && go.scene.IsValid();
        }


        /// <summary>
        /// Is this transform a prefab registered with a PathologicalGames pool?
        ///
        /// This is what makes 'KEY A' addressable at all. The pool's per-prefab
        /// registry is the game's own name for the thing, so it survives anything a
        /// path would not - and the item pipeline references these constantly.
        /// </summary>
        private static string LookupPool(Transform prefab)
        {
            if (_poolIndex == null) BuildPoolIndex();
            return _poolIndex != null && _poolIndex.TryGetValue(prefab.GetInstanceID(), out var id)
                ? id : null;
        }

        private static void BuildPoolIndex()
        {
            _poolIndex = new Dictionary<int, string>();
            var pools = Resources.FindObjectsOfTypeAll<PathologicalGames.SpawnPool>();
            if (pools == null) return;

            for (var i = 0; i < pools.Length; i++)
            {
                var pool = pools[i];
                if (pool == null) continue;
                var options = pool._perPrefabPoolOptions;
                if (options == null) continue;

                for (var k = 0; k < options.Count; k++)
                {
                    var entry = options[k];
                    if (entry == null || entry.prefab == null) continue;
                    var id = entry.prefab.GetInstanceID();
                    if (_poolIndex.ContainsKey(id)) continue;
                    _poolIndex[id] = $"pool:{pool.poolName}/{entry.prefab.name}";
                }
            }
        }

        /// <summary>Drop the cached pool index; call after pools change.</summary>
        public static void InvalidatePoolIndex() => _poolIndex = null;

        // ── RESOLVE: the mirror of Encode ────────────────────────────────────

        /// <summary>
        /// Turn an encoded reference back into an object.
        ///
        /// Reports WHY it failed rather than returning a bare null, because null is
        /// also a legitimate encoded value ("this field is unset") and the two must
        /// not be confused. An importer that cannot tell "deliberately empty" from
        /// "could not find it" will happily build a broken FSM and call it a success.
        ///
        /// Dispatches on the scheme prefix rather than trying each interpretation in
        /// turn: guessing would let a scene path accidentally match an asset name and
        /// resolve to the wrong object, which is the failure the prefixes exist to
        /// prevent.
        /// </summary>
        public static bool TryResolve(string encoded, Transform owner,
                                      out Object result, out string problem)
        {
            result = null;
            problem = null;

            if (encoded == null) return true;                       // legitimately unset
            if (encoded.StartsWith(Unresolved))
            {
                problem = "reference was already unresolved at export: " + encoded;
                return false;
            }

            if (encoded == "owner")
            {
                if (owner == null) { problem = "scheme 'owner' but no owner supplied"; return false; }
                result = owner.gameObject;
                return true;
            }

            var split = encoded.IndexOf(':');
            if (split < 0) { problem = $"no scheme prefix in '{encoded}'"; return false; }
            var scheme = encoded.Substring(0, split);
            var id     = encoded.Substring(split + 1);

            switch (scheme)
            {

                case "pool":
                {
                    if (_poolIndex == null) BuildPoolIndex();
                    foreach (var pair in _poolIndex)
                        if (pair.Value == encoded)
                        {
                            var t = FindTransformByInstanceId(pair.Key);
                            if (t == null) { problem = $"pool entry '{id}' no longer resolves"; return false; }
                            result = t.gameObject;
                            return true;
                        }
                    problem = $"no pooled prefab '{id}'";
                    return false;
                }

                case "uobj":
                {
                    // "<TypeFullName>:<name>" - split on the FIRST colon, because a
                    // type name never contains one and an asset name might.
                    var cut = id.IndexOf(':');
                    if (cut < 0)
                    {
                        problem = $"malformed uobj ref '{id}' - expected <type>:<name>";
                        return false;
                    }
                    var typeName = id.Substring(0, cut);
                    var assetName = id.Substring(cut + 1);

                    var type = FindType(typeName);
                    if (type == null)
                    {
                        problem = $"no type '{typeName}' in this build";
                        return false;
                    }

                    Object hit = null;
                    var seen = 0;
                    var population = Resources.FindObjectsOfTypeAll(type);
                    for (var i = 0; i < population.Length; i++)
                    {
                        var o = population[i];
                        if (o == null || o.name != assetName) continue;
                        seen++;
                        hit = o;
                    }

                    if (seen == 0)
                    {
                        // Distinguish "never loaded" from "does not exist" as far as we
                        // can: an empty population is the loader's problem, a non-empty
                        // one that lacks the name is the document's.
                        problem = population.Length == 0
                            ? $"no {typeName} is loaded at all, so '{assetName}' cannot be found"
                            : $"no {typeName} named '{assetName}' among {population.Length} loaded";
                        return false;
                    }
                    if (seen > 1)
                    {
                        // Refused rather than first-wins, matching `asset:`. Type+name
                        // is a strong identity for some types and a weak one for
                        // others - measured: unique for 3033 of 3036 AudioClip refs
                        // and 2839 of 2879 Material refs, but only 374 of 752 for Mesh
                        // and 24 of 415 for Texture2D. Guessing would wire an FSM to a
                        // plausible wrong asset, which nothing downstream would catch.
                        //
                        // WHY THIS IS NOT DISAMBIGUATED FURTHER - decided 2026-08-04,
                        // recorded because the regression suite reports ten of these
                        // every run and the question keeps looking new.
                        //
                        // The duplicates are real, not redundant copies. Measured on
                        // the card art: `garage-e` exists as 512x512 AND 256x256, both
                        // DXT1, same name - a resolution pair. Across all 596
                        // duplicated Texture2D names, 581 genuinely differ and only 15
                        // are content-identical. So refusing is right: picking either
                        // is a coin flip between a full and a half-resolution card,
                        // silently.
                        //
                        // A fix exists - record a disambiguator such as `:name@512x512`
                        // - and is deliberately not taken. The format's job is to carry
                        // what an author authored, not to become a complete asset
                        // resolution language; chasing every ambiguity through JSON is
                        // unbounded work. A consumer that genuinely needs one of these
                        // can select the object itself and write it onto the FSM after
                        // construction with the FSM tools, which is what they are for.
                        //
                        // Note there is no path to fall back on: AssetDatabase is
                        // editor-only, so a built game offers no location for an asset
                        // with no transform. Name is the only handle the format has.
                        problem = $"{seen} objects of type {typeName} are named '{assetName}'; cannot choose";
                        return false;
                    }

                    result = hit;
                    return true;
                }

                case "asset":
                {
                    var matches = FindByPath(id);
                    if (matches.Count == 0)
                    {
                        problem = $"nothing at path '{id}'";
                        return false;
                    }
                    if (matches.Count > 1)
                    {
                        // Refused, never first-wins. Two objects at the same full path
                        // means the format genuinely cannot tell them apart, and
                        // picking one would produce an FSM wired to a plausible wrong
                        // object - which nothing downstream would catch.
                        problem = $"{matches.Count} objects share the path '{id}'; cannot choose";
                        return false;
                    }
                    result = matches[0].gameObject;
                    return true;
                }
            }

            problem = $"unknown scheme '{scheme}'";
            return false;
        }

        /// <summary>
        /// Resolve a component reference of the form
        /// <c>&lt;objectRef&gt;#&lt;fsmName&gt;#&lt;ordinal&gt;</c>.
        ///
        /// The ordinal disambiguates the 0.12% of objects carrying two FSMs with the
        /// same name - always the PlayMaker default 'FSM'. Split from the RIGHT,
        /// because the object reference itself contains ':' and '/' and may contain
        /// almost anything else; only '#' is reserved.
        /// </summary>
        public static bool TryResolveComponent(string encoded, Transform owner,
                                               out PlayMakerFSM result, out string problem)
        {
            result = null;
            problem = null;
            if (string.IsNullOrEmpty(encoded)) return true;      // legitimately unset

            var lastHash = encoded.LastIndexOf('#');
            if (lastHash < 0) { problem = $"no ordinal in component ref '{encoded}'"; return false; }
            var prevHash = encoded.LastIndexOf('#', lastHash - 1);
            if (prevHash < 0) { problem = $"no fsm name in component ref '{encoded}'"; return false; }

            var objectRef = encoded.Substring(0, prevHash);
            var fsmName   = encoded.Substring(prevHash + 1, lastHash - prevHash - 1);
            if (!int.TryParse(encoded.Substring(lastHash + 1), out var ordinal))
            { problem = $"bad ordinal in '{encoded}'"; return false; }

            if (!TryResolve(objectRef, owner, out var obj, out problem)) return false;
            if (obj == null) return true;                         // object itself unset

            var t = obj.TryCast<GameObject>()?.transform ?? obj.TryCast<Component>()?.transform;
            if (t == null) { problem = $"'{objectRef}' has no transform"; return false; }

            var candidates = t.GetComponents<PlayMakerFSM>();
            var seen = 0;
            for (var i = 0; i < candidates.Length; i++)
            {
                if (candidates[i] == null || candidates[i].FsmName != fsmName) continue;
                if (seen == ordinal) { result = candidates[i]; return true; }
                seen++;
            }

            problem = $"no FSM '{fsmName}' #{ordinal} on '{objectRef}' ({seen} with that name)";
            return false;
        }

        // Type lookups are cached including MISSES: a document naming a type this build
        // does not have will name it once per parameter, and the assembly walk is the
        // expensive branch.
        private static readonly Dictionary<string, Il2CppSystem.Type> _typeCache
            = new Dictionary<string, Il2CppSystem.Type>();


        /// <summary>
        /// Assets matching an encoded identity.
        ///
        /// Matches the FULL PATH, not the leaf. Leaf names are heavily duplicated
        /// among assets - 37 prefabs contain a KEY A SPWN, 56 a TRUNK SPWN - which is
        /// the opposite of the scene-root population where 377 names were 377
        /// distinct. Two different populations; measuring one told us nothing about
        /// the other.
        ///
        /// A bare leaf name is still accepted, because JSON written before the path
        /// fix contains them. It will usually be ambiguous and refused, which is the
        /// right outcome - but refusing to even look would turn a recoverable file
        /// into an unreadable one.
        /// </summary>
        /// <summary>
        /// Assets whose FULL PATH equals this identity. Exact matching only.
        ///
        /// There is deliberately NO leaf-name fallback. An earlier version matched by
        /// leaf when the identity contained no slash, meaning to support JSON written
        /// before paths were encoded - and that guess is what made
        /// 'DETECTOR SHOVEL' (a prefab ROOT, whose full path IS just its name) collide
        /// with Workshop/_GAMEPLAY/.../DETECTOR SHOVEL. The identity was precise; the
        /// fallback threw the precision away.
        ///
        /// A fallback that resolves the WRONG object is worse than no resolution: the
        /// import succeeds and the FSM points somewhere plausible. Better to refuse
        /// and say so.
        ///
        /// The leaf comparison below is a cheap prefilter, not a fallback - it avoids
        /// building a path string for every one of ~143k transforms.
        /// </summary>
        /// <summary>
        /// A type by full name, cached. Tries Type.GetType first, then every loaded
        /// assembly - an il2cpp type is often not in the calling assembly's view.
        ///
        /// Plain Type.GetType works for every action type measured, so it is tried
        /// first; the AppDomain walk is the fallback that also succeeds and costs only
        /// the first lookup per type. Both were verified against
        /// HutongGames.PlayMaker.Actions.PmtSpawn, which lives in Assembly-CSharp
        /// DESPITE its PlayMaker namespace - a reminder that guessing the assembly from
        /// the namespace would be wrong.
        ///
        /// FsmImport carried a second copy of this as `ResolveType`, with its own cache
        /// and no try around Type.GetType, until 2026-08-15. One resolver, one cache.
        /// </summary>
        public static Il2CppSystem.Type FindType(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return null;
            if (_typeCache.TryGetValue(fullName, out var cached)) return cached;

            Il2CppSystem.Type found = null;
            try { found = Il2CppSystem.Type.GetType(fullName); }
            catch (System.Exception) { }

            if (found == null)
            {
                Il2CppSystem.Reflection.Assembly[] assemblies = null;
                try { assemblies = Il2CppSystem.AppDomain.CurrentDomain.GetAssemblies(); }
                catch (System.Exception) { }

                for (var i = 0; assemblies != null && i < assemblies.Length && found == null; i++)
                {
                    try { found = assemblies[i].GetType(fullName); }
                    catch (System.Exception) { }
                }
            }

            _typeCache[fullName] = found;
            return found;
        }

        /// <summary>
        /// Every transform whose FULL PATH is exactly <paramref name="path"/> - scene
        /// objects and assets alike.
        ///
        /// It used to filter to assets, with a separate `abs:` walking scene roots. The
        /// two are merged: measured at 375 root-level transforms with 375 distinct names,
        /// the split disambiguated nothing, and it left the two halves on DIFFERENT
        /// POLICIES - the scene walk took the first match while this counted and refused.
        ///
        /// The caller refuses on more than one hit. That is the point of returning a list
        /// rather than a first match, and it now covers scene paths too: 1428 parents in
        /// this game have same-named children, so a path CAN name two objects, and
        /// guessing between them wires an FSM to a plausible wrong one that nothing
        /// downstream would catch.
        /// </summary>
        private static List<Transform> FindByPath(string path)
        {
            var hits = new List<Transform>();
            var leaf = path.Substring(path.LastIndexOf('/') + 1);

            var all = Resources.FindObjectsOfTypeAll<Transform>();
            for (var i = 0; i < all.Length; i++)
            {
                var t = all[i];
                if (t == null || t.name != leaf) continue;    // prefilter
                if (TransformPath.Absolute(t) != path) continue;        // exact, or nothing
                hits.Add(t);
            }
            return hits;
        }

        private static Transform FindTransformByInstanceId(int id)
        {
            var all = Resources.FindObjectsOfTypeAll<Transform>();
            for (var i = 0; i < all.Length; i++)
                if (all[i] != null && all[i].GetInstanceID() == id) return all[i];
            return null;
        }
    }
}

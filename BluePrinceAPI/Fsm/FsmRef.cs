using System.Collections.Generic;
using UnityEngine;

namespace BluePrinceAPI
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
    /// So scene.IsValid() is STEP ZERO - a discriminator choosing which family of
    /// identity applies - and asset identity is co-equal with paths rather than a
    /// fallback behind them. Targeting a prefab is a normal, expected thing for this
    /// game's item pipeline to do, so it is never warned about; the only thing worth
    /// reporting is a reference we cannot encode at all.
    ///
    /// Paths are safe where they apply: 377 scene roots with 377 distinct names, and
    /// zero same-named siblings on any measured target path. Unity permits duplicate
    /// sibling names; this game does not use them.
    ///
    /// ── FORMAT ────────────────────────────────────────────────────────────
    ///
    ///   owner                     the FSM's own GameObject
    ///   rel:A/B/C                 path relative to the owner
    ///   abs:Root/A/B              full scene path
    ///   pool:Pickup/KEY A         a prefab registered with a PathologicalGames pool
    ///   asset:DeadEnd1            a non-scene object with no pool registration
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
            // These are assets by nature; name is the only identity available
            // without bundle provenance, which the manifest layer owns, not this one.
            if (transform == null)
                return "asset:" + (target.name ?? "");

            // STEP 0: scene or asset? This decides the family, and getting it wrong
            // means emitting a path for something that has none.
            if (!InScene(target))
            {
                var pooled = LookupPool(transform);
                if (pooled != null) return pooled;
                return "asset:" + (transform.name ?? "");
            }

            if (owner != null)
            {
                if (transform.GetInstanceID() == owner.GetInstanceID()) return "owner";

                var relative = RelativePath(transform, owner);
                if (relative != null) return "rel:" + relative;
            }

            return "abs:" + AbsolutePath(transform);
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

        /// <summary>Path from owner down to target, or null if not a descendant.</summary>
        private static string RelativePath(Transform target, Transform owner)
        {
            var parts = new List<string>();
            var node = target;
            var depth = 0;
            while (node != null && depth < 32)
            {
                if (node.GetInstanceID() == owner.GetInstanceID())
                {
                    parts.Reverse();
                    return string.Join("/", parts.ToArray());
                }
                parts.Add(node.name);
                node = node.parent;
                depth++;
            }
            return null;
        }

        private static string AbsolutePath(Transform target)
        {
            var parts = new List<string>();
            var node = target;
            var depth = 0;
            while (node != null && depth < 32)
            {
                parts.Add(node.name);
                node = node.parent;
                depth++;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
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
    }
}

using System.Collections.Generic;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// The live scene, as the room pipeline needs to see it: the specific objects it
    /// works through, and an index of every name in use.
    ///
    /// ── ONE CLASS BECAUSE THERE IS ONE RULE ──────────────────────────────────
    ///
    /// This was `SceneRefs` and `SceneNameCensus`, merged 2026-08-15. They were written
    /// apart and shared every caller - RoomApi, RoomBuilder and RoomValidator all used
    /// both - because they are two answers to one question, and they are governed by one
    /// fact: NOTHING HERE SURVIVES A SCENE LOAD. Everything under __SYSTEM is destroyed
    /// and rebuilt on every day transition, taking The Room Engines, Draft Code and the
    /// RoomDatabase with it, and the name index is a snapshot of a scene that no longer
    /// exists. Split across two files that rule was documented twice and enforced twice.
    ///
    /// Never cache a resolved instance across scenes, and never let a census outlive one.
    ///
    /// ── THE CENSUS, AND WHY IT IS WORTH ITS COST ─────────────────────────────
    ///
    /// The name-collision gate is the most valuable check the validator has and by far
    /// the most expensive. Measured live: 143,409 transforms in a loaded estate, 31 ms to
    /// fetch the array and 218 ms to walk it touching each element's name - the
    /// marshalling of 143k interop wrappers, not the comparison, is the cost.
    ///
    /// Every `Validate()` did that walk TWICE, once for the engine name and once for the
    /// prefab name. At 23 validations in a launch that is ~46 walks and ~10 seconds, and
    /// 20 of those were checking names unique BY CONSTRUCTION - the suite stamps a
    /// sequence number into every clone, so the gate spent 8.8 seconds proving a foregone
    /// conclusion. One walk answers all of them.
    ///
    /// WHAT MAKES IT SAFE. Two rules, and the second is the one that matters:
    ///
    ///   1. INVALIDATE ON SCENE LOAD. See above - a census outlives its scene by nothing.
    ///   2. NOTE WHAT WE CREATE. The API adds named objects DURING a pass - a prefab, an
    ///      engine, and every door and marker child. Without this, room B's validation
    ///      would run against a census taken before room A existed and miss a genuine
    ///      collision between two of our own rooms. That is the one failure a naive cache
    ///      introduces, and it is silent, so <see cref="Note"/> is called from the
    ///      object-creation helpers rather than from their callers.
    ///
    /// It remains a SNAPSHOT, and it always was: the game creates and destroys objects
    /// continuously, so even the uncached walk only ever answered "is this name taken at
    /// this instant". The census does not weaken that guarantee, it just stops
    /// re-establishing it 46 times.
    /// </summary>
    internal sealed class LiveScene
    {
        // ── the objects the pipeline works through ───────────────────────────

        public RoomDraftHelper Helper;
        public RoomDatabase    Database;
        public GameObject      RoomSources;   // "The Room Engines"

        /// <summary>
        /// Resolve everything from a single RoomDraftHelper lookup.
        ///
        /// Entering through the helper rather than by object path is deliberate:
        /// it hands us both the database and the engines parent, and it does not
        /// depend on __SYSTEM's hierarchy layout staying put.
        /// </summary>
        public static bool TryResolve(out LiveScene refs, out string reason)
        {
            refs = null;

            var helper = FindFirst<RoomDraftHelper>();
            if (helper == null)
            {
                reason = "no RoomDraftHelper in the scene (not a gameplay scene, or __SYSTEM not built yet)";
                return false;
            }

            var db = helper.Database;
            if (db == null)
            {
                reason = "RoomDraftHelper found but its Database is null";
                return false;
            }

            var sources = helper.RoomSources;
            if (sources == null)
            {
                reason = "RoomDraftHelper found but its RoomSources ('The Room Engines') is null";
                return false;
            }

            refs = new LiveScene { Helper = helper, Database = db, RoomSources = sources };
            reason = null;
            return true;
        }

        /// <summary>
        /// First live scene instance of a component type, including inactive
        /// ones. Resources.FindObjectsOfTypeAll also returns prefab assets, so
        /// the scene check is what keeps this to "what is actually running".
        /// </summary>
        private static T FindFirst<T>() where T : Component
        {
            var all = Resources.FindObjectsOfTypeAll<T>();
            if (all == null) return null;

            for (var i = 0; i < all.Length; i++)
            {
                var c = all[i];
                if (c == null) continue;
                if (!c.gameObject.scene.IsValid()) continue;   // asset, not a scene object
                return c;
            }
            return null;
        }

        /// <summary>
        /// Find a live scene GameObject by exact name, inactive included.
        ///
        /// GameObject.Find is tried first because it is cheap, but it only sees
        /// active objects; the fallback scan is what makes this reliable for
        /// rotators and pools that may be parked inactive.
        /// </summary>
        public static GameObject FindSceneObject(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;

            var quick = GameObject.Find(name);
            if (quick != null) return quick;

            var all = Resources.FindObjectsOfTypeAll<Transform>();
            if (all == null) return null;

            for (var i = 0; i < all.Length; i++)
            {
                var t = all[i];
                if (t == null) continue;
                if (t.name != name) continue;
                var go = t.gameObject;
                if (!go.scene.IsValid()) continue;
                return go;
            }
            return null;
        }

        /// <summary>
        /// Every picker list carrying this name.
        ///
        /// Deliberately returns all matches rather than one. The baseline lists
        /// under Room Lists &gt; UntouchedPickers and the live working copies
        /// under THE DRAFT &gt; PLAN PICKER share names, and a room needs to be
        /// in both, so matching by name joins both in one pass.
        /// </summary>
        public static List<PlayMakerArrayListProxy> FindPools(string poolName)
        {
            var found = new List<PlayMakerArrayListProxy>();
            if (string.IsNullOrEmpty(poolName)) return found;

            var all = Resources.FindObjectsOfTypeAll<PlayMakerArrayListProxy>();
            if (all == null) return found;

            for (var i = 0; i < all.Length; i++)
            {
                var p = all[i];
                if (p == null) continue;
                if (p.name != poolName) continue;
                if (!p.gameObject.scene.IsValid()) continue;
                found.Add(p);
            }
            return found;
        }

        // ── the name index ───────────────────────────────────────────────────

        private static Dictionary<string, int> _counts;
        private static int _builds;

        /// <summary>
        /// Drop the census. Called from the scene-load hook, because __SYSTEM and
        /// everything under it is gone by the next one.
        /// </summary>
        public static void Invalidate()
        {
            _counts = null;
        }

        /// <summary>
        /// How many live scene objects currently carry this name.
        ///
        /// THIS BACKS THE NAME-COLLISION GATE, and what makes the gate worth its cost
        /// is what a collision does: PlayMaker resolves objects by name and returns an
        /// arbitrary first match, so introducing a duplicate gives draft logic a
        /// coin-flip chance of grabbing the wrong one - a silent wrong-branch stall
        /// with no log output, which cost a full debugging cycle once already.
        ///
        /// There was once a `CountSceneObjectsNamed` one-line pass-through to this on
        /// the other half of what is now this class; it went in 2026-08-15.
        /// </summary>
        public static int CountNamed(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            EnsureBuilt();
            return _counts.TryGetValue(name, out var n) ? n : 0;
        }

        /// <summary>
        /// Record a name this API just brought into the scene.
        ///
        /// A no-op when no census is built — there is nothing to keep accurate,
        /// and the next build will see the object anyway.
        /// </summary>
        public static void Note(string name)
        {
            if (_counts == null || string.IsNullOrEmpty(name)) return;
            _counts[name] = _counts.TryGetValue(name, out var n) ? n + 1 : 1;
        }

        private static void EnsureBuilt()
        {
            if (_counts != null) return;

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var counts = new Dictionary<string, int>(4096);

            var all = Resources.FindObjectsOfTypeAll<Transform>();
            var scanned = 0;

            if (all != null)
            {
                for (var i = 0; i < all.Length; i++)
                {
                    var t = all[i];
                    if (t == null) continue;

                    // Assets, not scene objects. Resources.FindObjectsOfTypeAll
                    // returns prefab assets too, and a prefab's name is not a
                    // name anything in the scene resolves to.
                    if (!t.gameObject.scene.IsValid()) continue;

                    var name = t.name;
                    if (string.IsNullOrEmpty(name)) continue;

                    counts[name] = counts.TryGetValue(name, out var n) ? n + 1 : 1;
                    scanned++;
                }
            }

            _counts = counts;
            _builds++;
            watch.Stop();

            // Logged every build, deliberately. This is the expensive thing in
            // the whole validation path, so a build count that climbs past one or
            // two per scene is the signal that something is invalidating in a
            // loop - which would quietly restore the cost this class removed.
            Plugin.Logger?.LogInfo(
                $"scene name census #{_builds}: {counts.Count} distinct name(s) over " +
                $"{scanned} live object(s) of {(all == null ? 0 : all.Length)} transform(s), " +
                $"{watch.Elapsed.TotalMilliseconds:F0} ms.");
        }
    }
}

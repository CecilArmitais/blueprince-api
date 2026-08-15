using System.Collections.Generic;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// One pass over the scene's object names, reused for the rest of the scene.
    ///
    /// WHY THIS EXISTS. The name-collision gate is the most valuable check the
    /// validator has and by far the most expensive. Measured live: 143,409
    /// transforms in a loaded estate, 31 ms to fetch the array and 218 ms to walk
    /// it touching each element's name — the marshalling of 143k interop wrappers,
    /// not the comparison, is the cost.
    ///
    /// Every `Validate()` did that walk TWICE, once for the engine name and once
    /// for the prefab name. At 23 validations in a launch (2 rooms plus RoomLab's
    /// 21-case suite) that is ~46 walks and ~10 seconds, and 20 of those
    /// validations were checking names that were unique BY CONSTRUCTION — the
    /// suite stamps a sequence number into every clone, so the gate spent 8.8
    /// seconds proving a foregone conclusion.
    ///
    /// One walk answers all of them.
    ///
    /// WHAT MAKES IT SAFE. Two rules, and the second is the one that matters:
    ///
    ///   1. INVALIDATE ON SCENE LOAD. Everything under __SYSTEM is destroyed and
    ///      rebuilt on every day transition, so a census outlives its scene by
    ///      nothing. This mirrors SceneRefs, which documents the same rule.
    ///   2. NOTE WHAT WE CREATE. The API adds named objects DURING a pass — a
    ///      prefab, an engine, and every door and marker child. Without this, room
    ///      B's validation would run against a census taken before room A existed
    ///      and miss a genuine collision between two of our own rooms. That is the
    ///      one failure a naive cache introduces, and it is silent, so
    ///      <see cref="Note"/> is called from the object-creation helpers rather
    ///      than from their callers.
    ///
    /// It remains a SNAPSHOT, and it always was: the game creates and destroys
    /// objects continuously, so even the uncached walk only ever answered "is this
    /// name taken at this instant". The census does not weaken that guarantee, it
    /// just stops re-establishing it 46 times.
    /// </summary>
    internal static class SceneNameCensus
    {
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
        /// SceneRefs used to expose this as `CountSceneObjectsNamed`, a one-line
        /// pass-through to here; the indirection went in 2026-08-15 and its reasoning
        /// came with it.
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

using Il2CppSystem.Collections.Generic;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// WHICH LIST a pool's membership lives in. Every pool but one uses the proxy's LIVE
    /// `arrayList`; the outer-room pool uses its PREFILL. The two are forced in opposite
    /// directions by the same mechanism, so this cannot be a single policy.
    ///
    /// ── WHY THE OUTER POOL IS DIFFERENT ──────────────────────────────────────
    ///
    /// `OuterDraftManager.InitializeOutput` calls `PlayMakerArrayListProxy.Awake()` on its
    /// `InitialRoomList` before reading it, and `Awake` is destructive — decompiled:
    ///
    ///     _arrayList = new ArrayList();     // whatever was there is DISCARDED
    ///     PreFillArrayList(this);           // refilled from the prefill collection
    ///
    /// So on that pool a live-list entry is thrown away at the start of every draft,
    /// before anything reads it. Measured both ways: a room injected into the live list
    /// vanished on the next draft; the same room placed in the PREFILL was offered and
    /// charged its gem cost.
    ///
    /// ── WHY EVERY OTHER POOL IS NOT ──────────────────────────────────────────
    ///
    /// Nothing calls `Awake()` on the interior proxies during a session, and the proof is
    /// the working system: custom interior rooms are registered into the live list and
    /// they draft correctly, which is impossible if anything re-awoke those proxies —
    /// `PreFillArrayList` would replace the list with the authored prefill and our entries
    /// would be gone. Writing prefill for an interior pool would strand the room there
    /// permanently, because prefill only reaches `_arrayList` THROUGH `Awake()`.
    ///
    /// ── THE POOL NAME IS THE DISCRIMINATOR ───────────────────────────────────
    ///
    /// `OUTER ROOMS`, not `STANDALONE ARRAY`. Those two proxies carry identical stock
    /// contents, which is precisely why the wrong one was used for so long. Only
    /// `OUTER ROOMS` is `InitialRoomList`; `STANDALONE ARRAY` has two PlayMaker readers in
    /// the whole game and neither is a draw.
    ///
    /// See `games/blue-prince/drafting-pipeline.md`, "The OUTER draft is a SEPARATE ENGINE".
    /// </summary>
    internal static class PoolAccess
    {
        /// <summary>The one pool whose membership lives in the prefill.</summary>
        public const string PrefillPool = "OUTER ROOMS";

        public static bool UsesPrefill(string poolName)
            => string.Equals(poolName, PrefillPool, System.StringComparison.Ordinal);

        /// <summary>
        /// Add <paramref name="times"/> copies. Returns how many were actually added.
        ///
        /// The prefill branch REMOVES our engine first, so re-registering is level rather
        /// than cumulative. That guard exists only on this branch: the outer area is
        /// rebuilt daily and its prefill observed reverting to the authored eight, but the
        /// mechanism behind that reset is not established — so an unconditional add here
        /// would stack copies on any day the reset does not happen. The live-list branch
        /// keeps the original unconditional behaviour exactly.
        /// </summary>
        public static int Add(PlayMakerArrayListProxy proxy, string poolName,
                              GameObject engine, int times)
        {
            if (proxy == null || engine == null || times < 1) return 0;

            if (!UsesPrefill(poolName))
            {
                var live = proxy.arrayList;
                if (live == null) return 0;
                for (var k = 0; k < times; k++) live.Add(engine);
                return times;
            }

            var pre = proxy.preFillGameObjectList;
            if (pre == null) return 0;

            RemoveFromPrefill(proxy, pre, engine);
            for (var k = 0; k < times; k++) pre.Add(engine);
            proxy.preFillCount = pre.Count;
            return times;
        }

        /// <summary>Remove every occurrence of the engine. Returns how many went.</summary>
        public static int Remove(PlayMakerArrayListProxy proxy, string poolName, GameObject engine)
        {
            if (proxy == null || engine == null) return 0;

            if (!UsesPrefill(poolName))
            {
                var live = proxy.arrayList;
                if (live == null) return 0;

                // Backwards: removing shifts every later index down, and a forward loop
                // would skip the entry after each hit. With a weight above 1 the same
                // engine appears several times in one list, so that skip is not
                // hypothetical.
                var removed = 0;
                for (var k = live.Count - 1; k >= 0; k--)
                {
                    var o = live[k];
                    if (o == null) continue;
                    var go = o.TryCast<GameObject>();
                    if (go == null || go.GetInstanceID() != engine.GetInstanceID()) continue;
                    live.RemoveAt(k);
                    removed++;
                }
                return removed;
            }

            var pre = proxy.preFillGameObjectList;
            if (pre == null) return 0;
            var n = RemoveFromPrefill(proxy, pre, engine);
            proxy.preFillCount = pre.Count;
            return n;
        }

        /// <summary>Occurrences of the engine in whichever list this pool uses.</summary>
        public static int Count(PlayMakerArrayListProxy proxy, string poolName, GameObject engine)
        {
            if (proxy == null || engine == null) return 0;
            var wanted = engine.GetInstanceID();
            var hits = 0;

            if (!UsesPrefill(poolName))
            {
                var live = proxy.arrayList;
                if (live == null) return 0;
                for (var k = 0; k < live.Count; k++)
                {
                    var o = live[k];
                    if (o == null) continue;
                    var go = o.TryCast<GameObject>();
                    if (go != null && go.GetInstanceID() == wanted) hits++;
                }
                return hits;
            }

            var pre = proxy.preFillGameObjectList;
            if (pre == null) return 0;
            for (var k = 0; k < pre.Count; k++)
            {
                var go = pre[k];
                if (go != null && go.GetInstanceID() == wanted) hits++;
            }
            return hits;
        }

        /// <summary>Total entries in whichever list this pool uses, or -1 if absent.</summary>
        public static int Size(PlayMakerArrayListProxy proxy, string poolName)
        {
            if (proxy == null) return -1;
            if (!UsesPrefill(poolName))
            {
                var live = proxy.arrayList;
                return live == null ? -1 : live.Count;
            }
            var pre = proxy.preFillGameObjectList;
            return pre == null ? -1 : pre.Count;
        }

        /// <summary>Which list a pool's membership is read from, for log lines.</summary>
        public static string ListName(string poolName)
            => UsesPrefill(poolName) ? "prefill" : "live";

        private static int RemoveFromPrefill(PlayMakerArrayListProxy proxy,
                                             List<GameObject> pre, GameObject engine)
        {
            var wanted = engine.GetInstanceID();
            var removed = 0;
            for (var k = pre.Count - 1; k >= 0; k--)
            {
                var go = pre[k];
                if (go == null || go.GetInstanceID() != wanted) continue;
                pre.RemoveAt(k);
                removed++;
            }
            return removed;
        }
    }
}

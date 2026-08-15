using HutongGames.PlayMaker;
using Il2CppSystem.Collections.Generic;
using UnityEngine;
using BluePrinceAPI.FsmTools;

namespace BluePrinceAPI
{
    /// <summary>
    /// Everything the OUTER-ROOM pool needs that the other pools do not.
    ///
    /// Two separate pieces of special-casing, kept together because they are the same
    /// fact seen twice: the outer draft is a different engine from the interior picker.
    ///
    ///   1. WHICH LIST membership is written to (below) - prefill, not the live list.
    ///   2. The door's SPAWN fallback (bottom of this file) - without a retarget, a room
    ///      the door has no hardcoded state for becomes the Tomb.
    ///
    /// Getting a room OFFERED and getting it SPAWNED are independent, and both have to be
    /// handled or a custom outer room half-works in a way that reads as a crash.
    ///
    /// ── PART 1: WHICH LIST ──────────────────────────────────────────────────
    ///
    /// Every pool but one uses the proxy's LIVE `arrayList`; the outer-room pool uses its
    /// PREFILL. The two are forced in opposite directions by the same mechanism, so this
    /// cannot be a single policy.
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

        // ── PART 2: THE SPAWN FALLBACK ──────────────────────────────────────
        //
        // Joining the pool gets a room OFFERED. What happens after the player picks it is
        // a separate, name-driven mechanism on the door:
        //
        //     [Which Room]  eight StringCompares of $Room Name against literal names,
        //                   each firing into a state that PmtSpawns a HARDCODED prefab
        //                   at that room's own spawn transform.
        //                   No match -> event "0" -> State 5
        //     [State 5]     berry pick              -> FINISHED -> Cavern Room
        //                   Blessing Name != "Monk" -> "4"      -> Tomb
        //
        // So an unrecognised room becomes the TOMB - the game's error handler, and what a
        // custom outer room hits every time.
        //
        // ONE EDGE IS ENOUGH, because a generic spawn path already exists. Of the ten
        // states that spawn, nine name a prefab asset; `Monk Room` instead does
        //
        //     PmtSpawn  gameObject=$room engine  spawnTransform=Standard Room Spwn
        //
        // and `Cavern Room` resolves that generically - PLAN1 - ENGINE, then the engine's
        // own `Room Prefab`, which our engines carry exactly as stock ones do (verified
        // against TOMB, HOVEL, SHRINE, THE FOUNDATION). The nine guard states between them
        // are all skip-if-not-me tests against a specific prefab or named list, the chain
        // is strictly linear, and a custom room matches none of them.
        //
        // THE TOMB STILL WORKS: `Which Room` has its own `Tomb` compare firing its own
        // event "4" into its own transition. Only `State 5`'s edge moves; the two states
        // merely reuse the event name.
        //
        // NOT FIXED BY THIS: slot 1. `Standalone 1` never sends `Open Sesame`, so picking
        // the first card never enters the dispatch chain, and slot 1 has no gem-payment
        // path either. The game never trips that because its own route for a non-stock
        // outer room - the Monk blessing - is locked to slot 3.
        //
        // See `games/blue-prince/drafting-pipeline.md`.

        private const string DoorFsmObject = "Standalone Door Code";
        private const string FallbackState = "State 5";
        private const string FallbackEvent = "4";
        private const string GenericTarget = "Cavern Room";

        /// <summary>
        /// Re-point the door's spawn fallback at the generic path. Safe to call every
        /// scene load, and it has to be: the outer area is rebuilt daily and takes this
        /// FSM with it, so this has the same lifetime as pool membership.
        ///
        /// UNCONDITIONAL, deliberately. An earlier version only patched when some room
        /// already named the outer pool, which achieved nothing and broke the feature: a
        /// consumer that registers from the DraftSystemReady handler - which is the normal
        /// pattern, and what RoomLab does - has registered nothing at the moment this
        /// runs, so the check said "no outer rooms" and skipped silently every time.
        ///
        /// There was never anything to protect. The retarget only changes what happens to
        /// a drafted room whose name matches none of the eight stock outer rooms, and with
        /// no custom outer rooms in play that case cannot arise. Gating it added an
        /// ordering dependency in exchange for nothing.
        /// </summary>
        public static void PatchSpawnFallback()
        {
            var log = Plugin.Logger;

            var host = SceneRefs.FindSceneObject(DoorFsmObject);
            if (host == null)
            {
                log?.LogWarning(
                    $"outer draft: '{DoorFsmObject}' not found in this scene, so the " +
                    "spawn fallback could not be retargeted. A custom outer room picked " +
                    "from slot 2 or 3 will spawn the Tomb instead.");
                return;
            }

            PlayMakerFSM door = null;
            var fsms = host.GetComponents<PlayMakerFSM>();
            for (var i = 0; i < fsms.Length; i++)
            {
                if (fsms[i] == null || fsms[i].Fsm == null) continue;
                if (!fsms[i].Fsm.HasState(FallbackState)) continue;
                door = fsms[i];
                break;
            }
            if (door == null)
            {
                log?.LogWarning(
                    $"outer draft: no FSM on '{DoorFsmObject}' has a '{FallbackState}'. " +
                    "The door's shape has changed; the fallback was not retargeted.");
                return;
            }

            FsmState fallback = null;
            var states = door.Fsm.States;
            for (var i = 0; i < states.Length; i++)
                if (states[i] != null && states[i].Name == FallbackState) { fallback = states[i]; break; }

            // Already ours - an extra pass in the same scene. Quiet: that is expected.
            if (AlreadyRetargeted(fallback)) return;

            var res = FsmStructure.ChangeTransition(door.Fsm, fallback, FallbackEvent, GenericTarget);
            if (!res.Ok)
            {
                log?.LogError(
                    $"outer draft: could not retarget '{FallbackState}' --{FallbackEvent}--> " +
                    $"{GenericTarget}: {res.Failure}. Custom outer rooms will spawn the Tomb.");
                return;
            }

            log?.LogInfo(
                $"outer draft: '{FallbackState}' --{FallbackEvent}--> now '{res.After}' " +
                $"(was '{res.Before}'), so an unrecognised room reaches the generic spawn " +
                "instead of the Tomb. 'Which Room' keeps its own Tomb edge.");
        }

        /// <summary>
        /// Reads the RESOLVED reference, not the name. ToState is the decorative half -
        /// Fsm.DoTransition follows ToFsmState and bails when it is null - so a check
        /// against the string could report "already done" over an edit that never took.
        /// </summary>
        private static bool AlreadyRetargeted(FsmState state)
        {
            if (state == null) return false;
            var transitions = state.Transitions;
            if (transitions == null) return false;

            for (var i = 0; i < transitions.Length; i++)
            {
                var t = transitions[i];
                if (t == null || t.EventName != FallbackEvent) continue;
                var target = t.ToFsmState;
                return target != null && target.Name == GenericTarget;
            }
            return false;
        }
    }
}

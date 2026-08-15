using HutongGames.PlayMaker;
using UnityEngine;

namespace BluePrinceAPI.FsmTools
{
    /// <summary>
    /// Creating, cloning and destroying whole FSMs.
    ///
    /// ── CLONE IS A BUILT-IN, NOT SOMETHING WE WRITE ───────────────────────
    ///
    /// `new Fsm(source, overrideVariables)` is a genuine deep copy - measured by
    /// pointer identity, not by contents: name, StartState, description, states,
    /// events and variables all come across, and the states, actions and variable
    /// set are INDEPENDENT objects. Only one thing is left wrong, and it is the same
    /// gap as new FsmState(existing): every copied state's Fsm still points at the
    /// SOURCE machine. Re-parenting that is the whole job here.
    ///
    /// This is why Clone does NOT route through a JSON round trip, which was the
    /// other candidate. A one-call built-in beats a serializer that does not exist
    /// yet, and it leaves the JSON work an INDEPENDENT reference to check against
    /// rather than something that shares a fate with clone correctness.
    ///
    /// ── WHAT DESTROY HAS TO WORRY ABOUT, MEASURED ─────────────────────────
    ///
    /// A census of 12047 live FSMs in this game found ZERO using PlayMaker's
    /// sub-FSM machinery - no host, no rootFsm pointing elsewhere, no subFsmList
    /// entries. So tearing down a parent cannot orphan a child HERE. That is a fact
    /// about this game, not about PlayMaker, so Destroy refuses when it meets one
    /// rather than guessing: untested is not the same as impossible.
    ///
    /// PlayMakerFSM declares its own OnDestroy, so Unity's destroy path runs
    /// PlayMaker's teardown. The work before it is stopping a running machine and
    /// clearing anything queued against it.
    /// </summary>
    public static class FsmLifecycle
    {
        // ── CREATE ───────────────────────────────────────────────────────────

        /// <summary>
        /// A new, empty, valid FSM on a host object.
        ///
        /// EMPTY ARRAYS, NOT NULL, throughout: assigning PlayMakerFSM.Fsm always runs
        /// Fsm.Init, which dereferences states, events, globalTransitions and
        /// variables. A null there is an NRE inside il2cpp at attach time.
        ///
        /// Prefer an INACTIVE host. Init runs on assignment regardless of active
        /// state, but a machine on an active host can start on the next frame - so
        /// building on something live races the very edits you are about to make.
        /// </summary>
        public static PlayMakerFSM Create(GameObject host, string fsmName, string startStateName = null)
        {
            if (host == null)
            {
                Plugin.Logger?.LogError("FsmLifecycle.Create: host is null.");
                return null;
            }

            var component = host.AddComponent<PlayMakerFSM>();
            var fsm = new Fsm();
            fsm.name              = string.IsNullOrEmpty(fsmName) ? "FSM" : fsmName;
            fsm.states            = FsmArrays.Empty<FsmState>();
            fsm.events            = FsmArrays.Empty<FsmEvent>();
            fsm.globalTransitions = FsmArrays.Empty<FsmTransition>();
            fsm.variables         = new FsmVariables();

            component.Fsm = fsm;      // Fsm.Init runs here

            if (!string.IsNullOrEmpty(startStateName))
            {
                var state = new FsmState(fsm);
                state.Name        = startStateName;
                state.Transitions = FsmArrays.Empty<FsmTransition>();
                var added = FsmStructure.AddState(fsm, state);
                if (added.Ok) fsm.StartState = startStateName;
                else Plugin.Logger?.LogWarning($"FsmLifecycle.Create: {added}");
            }

            return component;
        }

        // ── CLONE ────────────────────────────────────────────────────────────

        /// <summary>
        /// A deep, independent copy of an FSM, not attached to anything.
        ///
        /// The copy constructor does the graph; this fixes the ownership it leaves
        /// pointing at the source, which is not cosmetic - an action whose State or
        /// Owner belongs to the original machine misbehaves in ways that look like a
        /// bug in the clone.
        /// </summary>
        public static Fsm Clone(Fsm source, string newName = null)
        {
            if (source == null)
            {
                Plugin.Logger?.LogError("FsmLifecycle.Clone: source is null.");
                return null;
            }

            var clone = new Fsm(source, source.Variables);
            if (!string.IsNullOrEmpty(newName)) clone.name = newName;

            Reparent(clone);
            return clone;
        }

        /// <summary>
        /// Clone an FSM onto a host object as a live component.
        ///
        /// Order matters and is the same trap as everywhere else: assigning Fsm runs
        /// Init, which rebuilds actions[] from actionData. Re-parenting therefore
        /// happens AFTER the assignment, not before, or Init discards the wiring.
        /// </summary>
        public static PlayMakerFSM CloneOnto(GameObject host, Fsm source, string newName = null)
        {
            if (host == null || source == null)
            {
                Plugin.Logger?.LogError("FsmLifecycle.CloneOnto: host or source is null.");
                return null;
            }

            var clone = new Fsm(source, source.Variables);
            if (!string.IsNullOrEmpty(newName)) clone.name = newName;

            var component = host.AddComponent<PlayMakerFSM>();
            component.Fsm = clone;

            Reparent(clone);

            var results = FsmCommit.Commit(clone);
            if (!FsmCommit.AllOk(results))
                FsmCommit.LogTo(results, $"CloneOnto({clone.name})");

            return component;
        }

        /// <summary>
        /// Point every state at this FSM, and every action at its state.
        ///
        /// The copy constructor copies the states but leaves each one's Fsm pointing
        /// at the SOURCE - measured. Nothing complains about it; it simply means the
        /// clone's states believe they belong to another machine.
        /// </summary>
        private static void Reparent(Fsm fsm)
        {
            if (fsm?.States == null) return;
            for (var i = 0; i < fsm.States.Length; i++)
            {
                var state = fsm.States[i];
                if (state == null) continue;
                state.Fsm = fsm;
                if (state.Transitions == null) state.Transitions = FsmArrays.Empty<FsmTransition>();
            }
            FsmStructure.RewireActions(fsm);
        }

        // ── DESTROY ──────────────────────────────────────────────────────────

        /// <summary>
        /// Tear down an FSM component.
        ///
        /// Stops a running machine and clears anything queued against it BEFORE the
        /// component goes away, so a delayed event cannot fire into a destroyed
        /// object. PlayMakerFSM's own OnDestroy does the rest.
        ///
        /// Refuses an FSM using PlayMaker's sub-FSM machinery. Zero of the 12047 live
        /// FSMs in this game use it, so this path is untested rather than merely
        /// unlikely - and quietly destroying a parent whose children we have never
        /// reasoned about is exactly the kind of "probably fine" that costs a day.
        /// Nothing is destroyed when it refuses.
        /// </summary>
        public static FsmEditResult Destroy(PlayMakerFSM component, bool immediate = true)
        {
            const string what = "Destroy";
            if (component == null) return FsmEditResult.Fail(what, "component is null");

            var fsm  = component.Fsm;
            var name = fsm?.name ?? component.FsmName ?? "<unnamed>";

            if (fsm != null && UsesSubFsms(fsm))
                return FsmEditResult.Fail(what,
                    $"FSM '{name}' uses PlayMaker's sub-FSM machinery (host/rootFsm/subFsmList). " +
                    "That path is untested here - no FSM in this game uses it - so teardown is " +
                    "refused rather than guessed at. Destroy the component directly if you mean it.");

            var wasStarted = fsm != null && fsm.Started;
            if (fsm != null)
            {
                // Order: kill what is queued, then stop. A delayed event surviving the
                // stop would fire into a machine that is on its way out.
                fsm.ClearDelayedEvents();
                if (wasStarted) fsm.Stop();
            }

            if (immediate) Object.DestroyImmediate(component);
            else           Object.Destroy(component);

            return FsmEditResult.Done($"{what}({name})",
                                      wasStarted ? "running" : "stopped",
                                      immediate ? "destroyed" : "destroy queued");
        }

        /// <summary>
        /// Whether this FSM participates in a sub-FSM relationship.
        ///
        /// Read through reflection because host, rootFsm and subFsmList are all
        /// private - and they are the fields that decide whether teardown is safe,
        /// so being unable to see them is not a reason to assume they are empty.
        /// </summary>
        public static bool UsesSubFsms(Fsm fsm)
        {
            if (fsm == null) return false;

            const Il2CppSystem.Reflection.BindingFlags flags =
                Il2CppSystem.Reflection.BindingFlags.Instance
              | Il2CppSystem.Reflection.BindingFlags.Public
              | Il2CppSystem.Reflection.BindingFlags.NonPublic;

            var type = fsm.GetIl2CppType();

            var host = type.GetField("host", flags)?.GetValue(fsm);
            if (host != null) return true;

            var root = type.GetField("rootFsm", flags)?.GetValue(fsm)?.TryCast<Fsm>();
            if (root != null && root.Pointer != fsm.Pointer) return true;

            var subs = type.GetField("subFsmList", flags)?.GetValue(fsm);
            if (subs != null)
            {
                var count = subs.GetIl2CppType().GetProperty("Count")?.GetValue(subs);
                if (count != null && count.Unbox<int>() > 0) return true;
            }

            return false;
        }
    }
}

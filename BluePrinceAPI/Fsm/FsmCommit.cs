using System.Collections.Generic;
using HutongGames.PlayMaker;

namespace BluePrinceAPI.FsmTools
{
    /// <summary>Outcome of persisting one state's actions.</summary>
    public readonly struct FsmCommitResult
    {
        public FsmCommitResult(string stateName, int actionCount, int serializedCount, string failure)
        {
            StateName       = stateName;
            ActionCount     = actionCount;
            SerializedCount = serializedCount;
            Failure         = failure;
        }

        public string StateName       { get; }
        public int    ActionCount     { get; }
        public int    SerializedCount { get; }
        public string Failure         { get; }

        public bool Ok => Failure == null;

        public override string ToString()
            => Ok
                ? $"'{StateName}': {ActionCount} action(s) persisted"
                : $"'{StateName}': FAILED - {Failure} (live {ActionCount}, serialized {SerializedCount})";
    }

    /// <summary>
    /// The single place that makes an action edit durable.
    ///
    /// ── THE TRAP THIS EXISTS TO CLOSE ───────────────────────────────────────
    ///
    /// FsmState stores actions TWICE: the live `actions[]` array, and a
    /// serialized `actionData` blob. Fsm.Init calls LoadActions()
    /// UNCONDITIONALLY and rebuilds `actions[]` from `actionData`. So any action
    /// installed by hand is provisional: it works until something re-inits the
    /// FSM - a clone's Awake, a scene load, a reassignment of PlayMakerFSM.Fsm -
    /// and is then silently replaced by whatever the blob says.
    ///
    /// A freshly constructed FsmState has a non-null but EMPTY actionData, so the
    /// rebuild produces a zero-length array. The state still enters, Active is
    /// still true, and nothing happens. There is no exception and no log line.
    ///
    /// FsmState.SaveActions() is the inverse of LoadActions and is public and
    /// functional in a shipped build. Calling it writes `actions[]` back into the
    /// blob so every later Init reconstructs the right thing.
    ///
    /// ── WHY ActionsLoaded IS NOT USED AS A CHECK ────────────────────────────
    ///
    /// It derives from `actions != null`, and a zero-length array is non-null, so
    /// it reads True both before and after a wipe. It looks exactly like the
    /// guard you want and detects nothing. Verification here compares COUNTS
    /// instead, which does distinguish the two cases.
    /// </summary>
    public static class FsmCommit
    {
        /// <summary>
        /// Persist one state's actions and verify the blob agrees with the array.
        ///
        /// Verification is not ceremony. SaveActions writing nothing looks
        /// identical to SaveActions working, right up until the next Init throws
        /// the edit away - at which point the cause is hours away from the symptom.
        /// </summary>
        public static FsmCommitResult Commit(FsmState state)
        {
            if (state == null)
                return new FsmCommitResult("<null>", 0, 0, "state is null");

            var name    = state.Name ?? "<unnamed>";
            var actions = state.Actions;
            var live    = actions == null ? 0 : actions.Length;

            state.SaveActions();

            var data = state.ActionData;
            if (data == null)
                return new FsmCommitResult(name, live, 0, "actionData is null after SaveActions");

            var names      = data.actionNames;
            var serialized = names == null ? 0 : names.Count;

            if (serialized != live)
                return new FsmCommitResult(name, live, serialized,
                    $"serialized count {serialized} does not match live count {live}");

            // Names as well as count. A blob with the right number of entries but
            // the wrong types would rebuild into a state that runs the wrong
            // actions - a far worse outcome than one that runs none, and one a
            // count check alone waves through.
            for (var i = 0; i < live; i++)
            {
                var action = actions[i];
                if (action == null)
                    return new FsmCommitResult(name, live, serialized, $"action[{i}] is null");

                var expected = action.GetIl2CppType().FullName;
                var actual   = names[i];
                if (expected != actual)
                    return new FsmCommitResult(name, live, serialized,
                        $"action[{i}] serialized as '{actual}' but is '{expected}'");
            }

            // ── RELOAD. Every action edit ends with PlayMaker rebuilding it. ──
            //
            // Hand-built actions are not equivalent to loaded ones, and the difference
            // is invisible until something runs. A BOUND parameter built by hand -
            // `new FsmInt("Count")` - carries the right NAME and points at nothing, so
            // the action reads and writes a private box while the variable it names
            // never moves. Measured: the action's wrapper read 1 while the variable it
            // was nominally bound to read 0. About one parameter in five is bound.
            //
            // `LoadActions()` rebuilds from the blob just written, and PlayMaker's own
            // loader resolves those bindings. Doing it HERE, at the commit choke point,
            // means no caller can forget: every path that edits actions - import, add,
            // remove, replace - already ends in a commit.
            //
            // Reload comes AFTER verification, not before, because verification compares
            // the serialized blob to the live array and reloading replaces that array.
            //
            // This is also why null VALUE wrappers are not preserved: the loader builds
            // a default where a hand-built action had none. That is PlayMaker's
            // behaviour, and matching it is the point - a committed FSM should be the
            // one the engine would have produced, not a hand-built approximation that
            // diverges the moment anything reloads it.
            state.LoadActions();

            // LoadActions leaves Owner/Fsm/State null - the documented artifact of
            // rebuilding outside InitStates - so rewiring is mandatory, not tidying.
            var reloaded = state.Actions;
            var owner    = state.Fsm == null ? null : state.Fsm.GameObject;
            for (var i = 0; reloaded != null && i < reloaded.Length; i++)
            {
                var action = reloaded[i];
                if (action == null) continue;
                action.Init(state);
                if (action.Owner == null && owner != null) action.Owner = owner;
            }

            return new FsmCommitResult(name, live, serialized, null);
        }

        /// <summary>
        /// Persist every state on an FSM.
        ///
        /// Does NOT stop at the first failure: a partial report naming one broken
        /// state hides the other four, and the caller almost always wants the
        /// whole picture before deciding what to do.
        /// </summary>
        public static List<FsmCommitResult> Commit(Fsm fsm)
        {
            var results = new List<FsmCommitResult>();
            if (fsm == null)
            {
                results.Add(new FsmCommitResult("<null fsm>", 0, 0, "fsm is null"));
                return results;
            }

            var states = fsm.States;
            if (states == null) return results;

            for (var i = 0; i < states.Length; i++)
                results.Add(Commit(states[i]));

            return results;
        }

        /// <summary>True when every state persisted cleanly.</summary>
        public static bool AllOk(List<FsmCommitResult> results)
        {
            if (results == null) return false;
            for (var i = 0; i < results.Count; i++)
                if (!results[i].Ok) return false;
            return true;
        }

        /// <summary>
        /// Log a commit batch, failures first.
        ///
        /// Failures first because a success list long enough to scroll is exactly
        /// when a single failure gets missed.
        /// </summary>
        public static void LogTo(List<FsmCommitResult> results, string context)
        {
            if (results == null) return;

            var failed = 0;
            for (var i = 0; i < results.Count; i++)
            {
                if (results[i].Ok) continue;
                failed++;
                Plugin.Logger?.LogError($"FsmCommit [{context}] {results[i]}");
            }

            if (failed == 0)
                Plugin.Logger?.LogInfo(
                    $"FsmCommit [{context}]: {results.Count} state(s) persisted cleanly.");
            else
                Plugin.Logger?.LogError(
                    $"FsmCommit [{context}]: {failed} of {results.Count} state(s) FAILED to persist. " +
                    "Those edits will be lost at the next Fsm.Init.");
        }
    }
}

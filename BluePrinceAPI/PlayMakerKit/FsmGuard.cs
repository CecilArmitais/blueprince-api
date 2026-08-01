using HutongGames.PlayMaker;
using UnityEngine;

namespace PlayMakerKit
{
    /// <summary>How strictly an edit refuses to touch a running FSM.</summary>
    public enum FsmEditPolicy
    {
        /// <summary>Refuse. The default, and what shipping code should use.</summary>
        Refuse,

        /// <summary>Warn loudly and proceed. For diagnosis, not for shipping.</summary>
        Warn,
    }

    /// <summary>
    /// Whether an FSM is safe to edit right now.
    ///
    /// ── WHY THIS IS A GUARD AND NOT ADVICE ─────────────────────────────────
    ///
    /// Editing a RUNNING FSM works, and that is the problem: it works well enough
    /// to be tempting and carries hazards the API cannot see. Testing an edit on a
    /// live machine means re-entering a state that is already active, which no
    /// game does - actions re-run mid-frame, OnEnter fires against a state that
    /// never exited, and any action holding per-entry bookkeeping is now wrong.
    ///
    /// The alternative costs nothing. Building on an inactive host produces an
    /// identical result: Fsm.Init runs when PlayMakerFSM.Fsm is assigned
    /// regardless of active state, so the whole graph initialises normally, while
    /// Started stays false and nothing can execute half-configured. Authoring on
    /// a template is strictly better again, because it is the only route that
    /// reaches clones the game has not created yet.
    ///
    /// So the guard is not conservatism about a risky operation - it is a nudge
    /// towards the route that is both safer AND more useful.
    /// </summary>
    public static class FsmGuard
    {
        /// <summary>
        /// Can this FSM be edited without touching a running machine?
        ///
        /// `reason` is populated on refusal and names what to do about it, because
        /// a guard that says "unsafe" without saying "edit the template instead"
        /// just gets bypassed.
        /// </summary>
        public static bool IsSafeToEdit(PlayMakerFSM component, out string reason)
        {
            reason = null;

            if (component == null)
            {
                reason = "PlayMakerFSM is null.";
                return false;
            }

            var fsm = component.Fsm;
            if (fsm == null)
            {
                reason = "PlayMakerFSM has no Fsm. Assign one before editing.";
                return false;
            }

            if (fsm.Started)
            {
                reason =
                    $"FSM '{component.FsmName}' is RUNNING (active state " +
                    $"'{fsm.ActiveStateName}'). Editing a started machine means re-entering a " +
                    "live state to test it. Edit the room template, or an inactive copy, instead.";
                return false;
            }

            // Active-but-not-started is legal and happens between Awake and the
            // first frame, but it is a race: the FSM may start before the edit is
            // finished, and the edit would then be half-applied when the start
            // state is entered.
            if (component.gameObject != null && component.gameObject.activeInHierarchy)
            {
                reason =
                    $"FSM '{component.FsmName}' is not started yet, but its host is ACTIVE and may " +
                    "start on the next frame - an edit could land half-applied. Deactivate the host, " +
                    "or edit the template.";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Apply the policy. Returns whether the caller should proceed.
        ///
        /// Refusals are logged as errors rather than thrown. A throw crossing back
        /// into il2cpp from a Unity callback is its own hazard, and this project's
        /// dominant failure mode is silence - a loud log that names the fix is what
        /// is actually missing, not an exception.
        /// </summary>
        public static bool Check(PlayMakerFSM component, FsmEditPolicy policy, string context)
        {
            if (IsSafeToEdit(component, out var reason)) return true;

            if (policy == FsmEditPolicy.Warn)
            {
                BluePrinceAPI.Plugin.Logger?.LogWarning(
                    $"FsmGuard [{context}]: proceeding on an unsafe target. {reason}");
                return true;
            }

            BluePrinceAPI.Plugin.Logger?.LogError(
                $"FsmGuard [{context}]: refused. {reason}");
            return false;
        }

        /// <summary>
        /// Whether an FSM has run at all.
        ///
        /// Use Started, NOT Initialized. `Initialized` reads True on objects whose
        /// Awake has never run - it is a serialized flag, and its name invites
        /// exactly the wrong inference. Started is the one that answers
        /// "has this machine executed".
        /// </summary>
        public static bool HasRun(Fsm fsm) => fsm != null && fsm.Started;
    }
}

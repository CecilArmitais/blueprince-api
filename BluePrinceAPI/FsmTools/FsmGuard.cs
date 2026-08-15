using HutongGames.PlayMaker;
using UnityEngine;

namespace BluePrinceAPI.FsmTools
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
    /// Whether an FSM is safe to edit right now — it refuses a machine that is
    /// running, or one whose host is active and could start mid-edit.
    ///
    /// EDIT AN INACTIVE HOST INSTEAD, or better, edit the template. Both produce an
    /// identical result at no cost, and the template route is the only one that
    /// reaches clones the game has not created yet. This is a nudge towards the
    /// better route rather than caution about a risky one — see docs/API-NOTES.md.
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
                Plugin.Logger?.LogWarning(
                    $"FsmGuard [{context}]: proceeding on an unsafe target. {reason}");
                return true;
            }

            Plugin.Logger?.LogError(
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

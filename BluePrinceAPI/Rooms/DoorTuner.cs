using HutongGames.PlayMaker;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// Retune one door's copy of the stock door-model FSM.
    ///
    /// WHY THIS EXISTS. Authors used to pick a door by template name, from a list
    /// of eight. Surveying those eight showed the names promise a choice they do
    /// not deliver: six of the seven hinged templates are mechanically and
    /// audibly identical, differing only in volume floats and 0.3s of handle
    /// timing. So the API always attaches `Basic Door B` and edits the values
    /// that actually varied — which is a strictly larger space than the eight
    /// templates covered, since the values are now continuous.
    ///
    /// WHY IT IS SAFE. FSM instance data is per-instance and NOT shared with the
    /// template. Verified by writing a sentinel into one door's OPEN DOOR handle
    /// tween and re-reading two stock doors on the same `Basic Door B`: both
    /// unchanged, and the original restored exactly. Without that result this
    /// whole approach would silently retune every door in the game.
    ///
    /// HOW TARGETS ARE FOUND. By STATE NAME for which value applies, then by a
    /// property of the action for which action it is:
    ///
    ///   which state   `OPEN DOOR` and `Cheat Tab` turn the handle open;
    ///                 `Handle Back` returns it. `State 2` is the LOCKED rattle -
    ///                 its handle tween is a 10 degree jiggle that is its own
    ///                 authored value, NOT the open rotation. The first live pass
    ///                 proved this the hard way: an axis-only rule rewrote the
    ///                 jiggle to the full open angle on every door, logged as
    ///                 `[State 2] z 10 -> 36`. State names are safe to depend on
    ///                 here because the template is fixed - always `Basic Door B`
    ///                 - and the survey confirmed all five names on it.
    ///   which action  the handle turns about Z, the panel about Y. Both live in
    ///                 OPEN DOOR, and an index-based pick that guessed wrong
    ///                 would rotate the PANEL by 36 degrees - a door stuck ajar,
    ///                 with nothing logged. The open sound is the PlayRandomSound
    ///                 (the game alternates GenericOpen5/6, in `Handle Back`);
    ///                 the locked rattle is the single-clip PlaySound in
    ///                 `State 2`. Both confirmed live 2026-07-29: the volume
    ///                 writes landed on exactly those actions.
    ///
    /// Anything not recognised is left alone and REPORTED. A tuner that silently
    /// matches nothing looks exactly like a tuner that worked.
    /// </summary>
    internal static class DoorTuner
    {
        // The template's own state names, confirmed on the live Basic Door B
        // copy (5 states, 13 actions). Safe to depend on precisely because the
        // template is fixed; if the game renames them the matched-count warning
        // below fires on every door.
        private const string OpenState       = "OPEN DOOR";
        private const string CheatState      = "Cheat Tab";
        private const string HandleBackState = "Handle Back";

        /// <summary>
        /// Apply a door's traits to its own FSM copy. Returns how many fields
        /// were actually written, so the caller can tell "tuned" from "found
        /// nothing to tune".
        /// </summary>
        public static int Apply(PlayMakerFSM fsm, DoorDefinition spec, string roomId, string dir)
        {
            var log = Plugin.Logger;

            if (fsm == null || fsm.Fsm == null || fsm.Fsm.States == null)
            {
                log?.LogError(
                    $"room '{roomId}': {dir} door has no FSM state list to tune. " +
                    "Handle rotation and volumes are unchanged from the stock template.");
                return 0;
            }

            var states  = fsm.Fsm.States;
            var written = 0;
            var matched = 0;
            var seen    = 0;

            for (var s = 0; s < states.Length; s++)
            {
                var state = states[s];
                if (state == null || state.Actions == null) continue;

                // Which trait applies here is a fact about the STATE. States that
                // carry neither meaning (State 2's locked jiggle, State 3's
                // GetChild) keep their rotations untouched.
                var stateName = state.Name ?? string.Empty;
                float rotationTarget;
                var tuneRotation = true;
                switch (stateName)
                {
                    case OpenState:
                    case CheatState:      rotationTarget = spec.HandleRotation;       break;
                    case HandleBackState: rotationTarget = spec.HandleReturnRotation; break;
                    default:              rotationTarget = 0f; tuneRotation = false;  break;
                }

                for (var a = 0; a < state.Actions.Length; a++)
                {
                    var action = state.Actions[a];
                    if (action == null) continue;
                    seen++;

                    var typeName = action.GetIl2CppType().Name ?? string.Empty;

                    if (typeName.Contains("iTweenRotateTo"))
                    {
                        if (!tuneRotation) continue;

                        // The axis guard exists to tell the handle from the
                        // panel, and Handle Back is the one state with no panel
                        // tween to confuse - it holds exactly one tween, the
                        // handle's return. It NEEDS the exemption: the stock
                        // return vector is all-zero, and a zero vector fails
                        // every dominance test, which silently made
                        // handleReturnRotation a no-op (doors matched 4 actions
                        // when the anatomy says 5).
                        var handleIsUnambiguous = stateName == HandleBackState;
                        written += TuneRotation(action, rotationTarget, handleIsUnambiguous,
                                                ref matched, stateName, roomId, dir, typeName);
                    }
                    else if (typeName.Contains("PlayRandomSound"))
                    {
                        written += TuneVolume(action, spec.OpenVolume, "open", ref matched,
                                              stateName, roomId, dir, typeName);
                    }
                    else if (typeName.Contains("PlaySound") || typeName.Contains("AudioPlay"))
                    {
                        written += TuneVolume(action, spec.LockedVolume, "locked", ref matched,
                                              stateName, roomId, dir, typeName);
                    }
                }
            }

            // MATCHED and WRITTEN are different facts, and conflating them was a
            // bug: a door whose traits all equal stock writes nothing, which is
            // correct - warning on it would train the reader to ignore the
            // warning. What must never be silent is matching nothing, which is
            // what an FSM with no loaded states or renamed states produces.
            if (matched == 0)
            {
                log?.LogWarning(
                    $"room '{roomId}': {dir} door - matched NO tunable actions across " +
                    $"{states.Length} state(s) and {seen} action(s). The door will still " +
                    "work; it keeps the stock template's handle rotation and volumes.");
            }
            else
            {
                log?.LogInfo(
                    $"room '{roomId}': {dir} door - {written} field(s) written, " +
                    $"{matched} tunable action(s) matched across {states.Length} state(s).");
            }
            return written;
        }

        /// <summary>
        /// Set a tween's rotation, but only when it is the HANDLE's.
        ///
        /// The axis test is the safety mechanism, not an optimisation. Stock
        /// handles turn (0, 0, 36) and stock panels swing (0, 88, 0), so "Z
        /// dominates" identifies the handle without depending on action order.
        /// A tween whose vector is all-zero or Y-dominant is left alone -
        /// EXCEPT when the caller says the state has only one tween
        /// (Handle Back), where the stock vector is all-zero and the guard
        /// would reject the very tween the trait exists to set.
        /// </summary>
        private static int TuneRotation(FsmStateAction action, float target,
                                        bool handleIsUnambiguous, ref int matched,
                                        string stateName, string roomId, string dir,
                                        string typeName)
        {
            if (!TryFindVector(action, out var vec, out var fieldName)) return 0;

            var v = vec.Value;
            if (!handleIsUnambiguous && Mathf.Abs(v.z) <= Mathf.Abs(v.y))
                return 0;   // the panel, or nothing

            matched++;
            var before = v.z;
            if (Mathf.Approximately(before, target)) return 0;

            // Preserve the sign the template shipped with. Stock values are
            // positive, but a mirrored door could legitimately be negative, and
            // an author asking for "36 degrees" means the magnitude.
            var signed = before < 0f ? -Mathf.Abs(target) : Mathf.Abs(target);
            vec.Value = new Vector3(v.x, v.y, signed);

            Plugin.Logger?.LogInfo(
                $"room '{roomId}': {dir} door [{stateName}] {typeName}.{fieldName}.z " +
                $"{before:F3} -> {signed:F3}");
            return 1;
        }

        /// <summary>Set a sound action's volume, reporting the value it replaced.</summary>
        private static int TuneVolume(FsmStateAction action, float target, string kind,
                                      ref int matched, string stateName, string roomId,
                                      string dir, string typeName)
        {
            if (!TryFindFloat(action, "volume", out var f, out var fieldName)) return 0;

            matched++;
            var before = f.Value;
            if (Mathf.Approximately(before, target)) return 0;

            f.Value = target;
            Plugin.Logger?.LogInfo(
                $"room '{roomId}': {dir} door [{stateName}] {typeName}.{fieldName} " +
                $"({kind}) {before:F3} -> {target:F3}");
            return 1;
        }

        /// <summary>
        /// The action's rotation vector.
        ///
        /// Found by TYPE first and name second: any FsmVector3 on an
        /// iTweenRotateTo is a rotation, and PlayMaker's own field name
        /// (`vectorRotation`) is preferred only to break ties. Matching on the
        /// name alone would break on a PlayMaker version that renamed it, which
        /// is exactly the kind of dependency worth not having.
        /// </summary>
        private static bool TryFindVector(FsmStateAction action, out FsmVector3 found, out string name)
        {
            found = null;
            name  = null;

            var fields = action.GetIl2CppType().GetFields();
            for (var i = 0; i < fields.Length; i++)
            {
                var fi = fields[i];
                var value = fi.GetValue(action);
                if (value == null) continue;

                var v = value.TryCast<FsmVector3>();
                if (v == null) continue;

                var fieldName = fi.Name ?? string.Empty;
                if (fieldName.ToLowerInvariant().Contains("vector"))
                {
                    found = v;
                    name  = fieldName;
                    return true;
                }

                if (found == null) { found = v; name = fieldName; }
            }
            return found != null;
        }

        /// <summary>An FsmFloat field, preferring one whose name matches.</summary>
        private static bool TryFindFloat(FsmStateAction action, string preferred,
                                         out FsmFloat found, out string name)
        {
            found = null;
            name  = null;

            var fields = action.GetIl2CppType().GetFields();
            for (var i = 0; i < fields.Length; i++)
            {
                var fi = fields[i];
                var value = fi.GetValue(action);
                if (value == null) continue;

                var f = value.TryCast<FsmFloat>();
                if (f == null) continue;

                var fieldName = fi.Name ?? string.Empty;
                if (fieldName.ToLowerInvariant().Contains(preferred))
                {
                    found = f;
                    name  = fieldName;
                    return true;
                }
            }

            // Deliberately NO fallback to "the first float". An iTween action
            // carries time, delay and speed floats; picking one at random and
            // calling it volume would produce a door that opens over 0.015
            // seconds and reports success.
            return false;
        }
    }
}

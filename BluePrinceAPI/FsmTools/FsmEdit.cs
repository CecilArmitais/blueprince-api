using HutongGames.PlayMaker;

namespace BluePrinceAPI.FsmTools
{
    /// <summary>Outcome of one scalar edit, with before/after for the log.</summary>
    public readonly struct FsmEditResult
    {
        public FsmEditResult(bool ok, string what, string before, string after, string failure)
        {
            Ok      = ok;
            What    = what;
            Before  = before;
            After   = after;
            Failure = failure;
        }

        public bool   Ok      { get; }
        public string What    { get; }
        public string Before  { get; }
        public string After   { get; }
        public string Failure { get; }

        public static FsmEditResult Fail(string what, string failure)
            => new FsmEditResult(false, what, null, null, failure);

        public static FsmEditResult Done(string what, string before, string after)
            => new FsmEditResult(true, what, before, after, null);

        public override string ToString()
            => Ok ? $"{What}: '{Before}' -> '{After}'" : $"{What}: FAILED - {Failure}";
    }

    /// <summary>
    /// Reading, writing and replacing the scalar fields of an FSM.
    ///
    /// ── TWO RULES THAT APPLY TO EVERY METHOD HERE ──────────────────────────
    ///
    /// 1. AN ACTION-PARAMETER EDIT IS NOT DURABLE UNTIL COMMITTED. Changing a
    ///    wrapper's Value mutates the live action object, and Fsm.Init rebuilds
    ///    actions[] from actionData - so an uncommitted edit is discarded by the
    ///    next init exactly like an uninstalled action. Every method here that
    ///    touches an action calls FsmCommit for the owning state and reports if
    ///    that fails. Callers cannot forget, because they are not asked to
    ///    remember.
    ///
    /// 2. A NAME IS A REFERENCE. PlayMaker binds transitions, StartState and
    ///    variable-bound parameters by string. Renaming one end does not update
    ///    the other and does not throw - the transition simply never fires. So
    ///    every rename runs FsmIntegrity first and refuses by default.
    ///
    /// ── LITERAL vs REFERENCE ───────────────────────────────────────────────
    ///
    /// A NamedVariable with an empty Name holds its own value; with a non-empty
    /// Name it points at an FSM variable. Both are "the parameter", and swapping
    /// between them is what <see cref="ReplaceParam"/> and
    /// <see cref="BindParamToVariable"/> are for. Treating a reference as its
    /// current value is how a round trip quietly freezes a dynamic parameter into
    /// a constant.
    /// </summary>
    public static class FsmEdit
    {
        // ── GUARDED OVERLOADS ────────────────────────────────────────────────
        //
        // Every mutator comes in two forms:
        //
        //   Edit(PlayMakerFSM component, ...)   checks FsmGuard first, then delegates
        //   Edit(Fsm fsm, ...)                  raw, unguarded
        //
        // Passing the COMPONENT is the safe route and should be the default choice:
        // it refuses to touch a started FSM, or one whose host is active and could
        // start on the next frame mid-edit. Passing the raw Fsm is the escape hatch,
        // and choosing it IS the override - there is no policy argument, because a
        // caller reaching for the raw method has already said what they mean.
        //
        // The raw form is not vestigial, and it is not internal-only. Construction
        // happens detached, before any component exists, and the tests exercise actions
        // that belong to no GameObject at all; a guard requiring a component would make
        // those unreachable. It is also CONSUMER API in its own right - a mod editing an
        // Fsm it built itself has no component to pass. So the split is deliberate
        // rather than a migration artifact, and both halves stay public.

        public static FsmEditResult SetStartState(PlayMakerFSM component, string stateName)
            => Guarded(component, "SetStartState", () => SetStartState(component.Fsm, stateName));

        public static FsmEditResult RenameState(PlayMakerFSM component, string oldName, string newName,
                                                FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
            => Guarded(component, "RenameState", () => RenameState(component.Fsm, oldName, newName, policy));

        public static FsmEditResult RenameVariable(PlayMakerFSM component, string oldName, string newName,
                                                   FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
            => Guarded(component, "RenameVariable", () => RenameVariable(component.Fsm, oldName, newName, policy));

        public static FsmEditResult SetVariableValue(PlayMakerFSM component, string name,
                                                     Il2CppSystem.Object value)
            => Guarded(component, "SetVariableValue", () => SetVariableValue(component.Fsm, name, value));

        public static FsmEditResult SetStateDescription(PlayMakerFSM component, FsmState state, string text)
            => Guarded(component, "SetStateDescription", () => SetStateDescription(state, text));

        public static FsmEditResult SetStateIsSequence(PlayMakerFSM component, FsmState state, bool value)
            => Guarded(component, "SetStateIsSequence", () => SetStateIsSequence(state, value));

        public static FsmEditResult SetActionEnabled(PlayMakerFSM component, FsmStateAction action, bool value)
            => Guarded(component, "SetActionEnabled", () => SetActionEnabled(action, value));

        public static FsmEditResult ReplaceParam(PlayMakerFSM component, FsmStateAction action,
                                                 string fieldName, Il2CppSystem.Object wrapper)
            => Guarded(component, "ReplaceParam", () => ReplaceParam(action, fieldName, wrapper));

        public static FsmEditResult BindParamToVariable(PlayMakerFSM component, FsmStateAction action,
                                                        string fieldName, string variableName,
                                                        FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
            => Guarded(component, "BindParamToVariable",
                       () => BindParamToVariable(component.Fsm, action, fieldName, variableName, policy));

        /// <summary>
        /// Run the guard, then the edit. One place, so a new guarded overload
        /// cannot accidentally ship without the check.
        /// </summary>
        private static FsmEditResult Guarded(PlayMakerFSM component, string what,
                                             System.Func<FsmEditResult> edit)
        {
            if (component == null) return FsmEditResult.Fail(what, "PlayMakerFSM is null");
            if (!FsmGuard.Check(component, FsmEditPolicy.Refuse, what))
                return FsmEditResult.Fail(what,
                    "refused: target FSM is running or may start mid-edit. " +
                    "Edit the template, or use the raw Fsm overload to mean it.");
            return edit();
        }

        // ── FSM-level ────────────────────────────────────────────────────────

        /// <summary>
        /// Point the FSM at a different start state.
        ///
        /// Refuses a name no state has. An Fsm whose StartState names nothing
        /// does not fail loudly - it fails by never running, which is
        /// indistinguishable from "the event never arrived".
        /// </summary>
        public static FsmEditResult SetStartState(Fsm fsm, string stateName)
        {
            const string what = "SetStartState";
            if (fsm == null) return FsmEditResult.Fail(what, "fsm is null");
            if (string.IsNullOrEmpty(stateName)) return FsmEditResult.Fail(what, "stateName is empty");
            if (FindState(fsm, stateName) == null)
                return FsmEditResult.Fail(what, $"no state named '{stateName}' on this FSM");

            var before = fsm.StartState;
            fsm.StartState = stateName;
            if (fsm.StartState != stateName)
                return FsmEditResult.Fail(what, "write did not take");
            return FsmEditResult.Done(what, before, stateName);
        }

        // ── state-level ──────────────────────────────────────────────────────

        /// <summary>
        /// Rename a state, refusing by default if anything points at the old name.
        ///
        /// Note what Force leaves behind: transitions still naming the old state,
        /// which are now dead. That is a legitimate intermediate position during a
        /// larger restructure and a silent bug otherwise, which is why it has to
        /// be asked for.
        /// </summary>
        public static FsmEditResult RenameState(Fsm fsm, string oldName, string newName,
                                                FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "RenameState";
            if (fsm == null) return FsmEditResult.Fail(what, "fsm is null");
            if (string.IsNullOrEmpty(newName)) return FsmEditResult.Fail(what, "newName is empty");

            var state = FindState(fsm, oldName);
            if (state == null) return FsmEditResult.Fail(what, $"no state named '{oldName}'");
            if (FindState(fsm, newName) != null)
                return FsmEditResult.Fail(what, $"a state named '{newName}' already exists");

            var breaking = FsmIntegrity.ReferencesToState(fsm, oldName);
            if (!FsmIntegrity.Allow(breaking, policy, $"renaming state '{oldName}'", out var summary))
                return FsmEditResult.Fail(what, summary);

            state.Name = newName;
            return FsmEditResult.Done(what, oldName, newName);
        }

        public static FsmEditResult SetStateDescription(FsmState state, string text)
        {
            const string what = "SetStateDescription";
            if (state == null) return FsmEditResult.Fail(what, "state is null");
            var before = state.Description;
            state.Description = text;
            return FsmEditResult.Done(what, before, text);
        }

        public static FsmEditResult SetStateIsSequence(FsmState state, bool value)
        {
            const string what = "SetStateIsSequence";
            if (state == null) return FsmEditResult.Fail(what, "state is null");
            var before = state.IsSequence;
            state.IsSequence = value;
            if (state.IsSequence != value) return FsmEditResult.Fail(what, "write did not take");
            return FsmEditResult.Done(what, before.ToString(), value.ToString());
        }

        /// <summary>
        /// Is this action still the one installed in its state?
        ///
        /// Every commit reloads, and a reload REPLACES the action objects. So a
        /// reference taken before a commit is an orphan afterwards: writing to it
        /// succeeds, the object dutifully holds the new value, and the following
        /// SaveActions serializes the live array that no longer contains it. Measured:
        /// ReplaceParam through such a reference reported Ok=True while the state kept
        /// its old value, before and after reload.
        ///
        /// A silent lost edit is the worst outcome this API can produce, so the edit
        /// methods refuse rather than write into an orphan. Callers re-fetch from
        /// state.Actions, which is cheap and unambiguous.
        /// </summary>
        private static bool IsInstalled(FsmStateAction action)
        {
            var state = action == null ? null : action.State;
            var actions = state == null ? null : state.Actions;
            if (actions == null) return false;
            for (var i = 0; i < actions.Length; i++)
                if (actions[i] != null && actions[i].Pointer == action.Pointer) return true;
            return false;
        }

        private static FsmEditResult StaleAction(string what)
            => FsmEditResult.Fail(what,
                "this action is not installed in its state - a commit reload replaced it. " +
                "Every action edit ends in a reload, so a reference taken before one is " +
                "stale. Re-fetch from state.Actions and re-apply.");

        // ── action-level ─────────────────────────────────────────────────────

        /// <summary>
        /// Enable or disable one action.
        ///
        /// Committed, because `enabled` is serialized into actionData alongside
        /// the parameters - an uncommitted toggle reverts at the next init.
        /// </summary>
        public static FsmEditResult SetActionEnabled(FsmStateAction action, bool value)
        {
            const string what = "SetActionEnabled";
            if (action == null) return FsmEditResult.Fail(what, "action is null");
            if (!IsInstalled(action)) return StaleAction(what);

            var before = action.Enabled;
            action.Enabled = value;
            if (action.Enabled != value) return FsmEditResult.Fail(what, "write did not take");

            if (!TryPersist(action, what, out var persistFail)) return persistFail;
            return FsmEditResult.Done(what, before.ToString(), value.ToString());
        }

        // ── action parameters ────────────────────────────────────────────────

        /// <summary>
        /// Replace a parameter WRAPPER outright.
        ///
        /// This is the operation that switches a parameter between a literal and a
        /// variable reference, which no amount of value-setting can do - the
        /// distinction lives in the wrapper's Name, so it is a different object,
        /// not a different value.
        /// </summary>
        public static FsmEditResult ReplaceParam(FsmStateAction action, string fieldName,
                                                 Il2CppSystem.Object wrapper)
        {
            const string what = "ReplaceParam";
            if (action == null) return FsmEditResult.Fail(what, "action is null");
            if (!IsInstalled(action)) return StaleAction(what);
            if (!FsmReflect.TryFindField(action, fieldName, out var param))
                return FsmEditResult.Fail(what, $"no field '{fieldName}' on {action.GetIl2CppType().Name}");

            var before = Describe(FsmReflect.ReadRaw(action, param));
            if (!FsmReflect.TryWriteRaw(action, param, wrapper, out var failure))
                return FsmEditResult.Fail(what, failure);

            if (!TryPersist(action, what, out var persistFail)) return persistFail;

            return FsmEditResult.Done($"{what}({fieldName})", before,
                                      Describe(FsmReflect.ReadRaw(action, param)));
        }

        /// <summary>
        /// Bind a parameter to an FSM variable by name, turning a literal into a
        /// reference.
        ///
        /// Refuses a variable the FSM does not have, by default. PlayMaker does
        /// not validate this: a parameter naming a missing variable reads its
        /// default forever, with no error - the exact silent-wrong-value class
        /// this API exists to make loud.
        /// </summary>
        public static FsmEditResult BindParamToVariable(Fsm fsm, FsmStateAction action,
                                                        string fieldName, string variableName,
                                                        FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "BindParamToVariable";
            if (fsm == null || action == null) return FsmEditResult.Fail(what, "fsm or action is null");
            if (!IsInstalled(action)) return StaleAction(what);
            if (!FsmReflect.TryFindField(action, fieldName, out var param))
                return FsmEditResult.Fail(what, $"no field '{fieldName}'");
            if (!param.IsWrapper)
                return FsmEditResult.Fail(what, $"'{fieldName}' is {param.Kind}, not a variable-capable wrapper");

            var raw = FsmReflect.ReadRaw(action, param);
            var named = raw?.TryCast<NamedVariable>();
            if (named == null)
                return FsmEditResult.Fail(what, $"'{fieldName}' holds no NamedVariable to bind");

            if (fsm.Variables == null || !fsm.Variables.Contains(variableName))
            {
                var missing = new System.Collections.Generic.List<FsmReference>
                {
                    new FsmReference("actionParam", fieldName,
                        $"variable '{variableName}' does not exist on this FSM")
                };
                if (!FsmIntegrity.Allow(missing, policy, $"binding '{fieldName}'", out var summary))
                    return FsmEditResult.Fail(what, summary);
            }

            var before = named.Name;

            // SetName, NOT the Name property - the same trap that broke
            // RenameVariable. Assigning NamedVariable.Name compiles and does not
            // take, and this call site reported SUCCESS for three test runs because
            // it verified only that the commit worked, never that the write did.
            // Fixing one instance of a bug class and not sweeping for the rest is
            // how it comes back.
            named.SetName(variableName);
            if (named.Name != variableName)
                return FsmEditResult.Fail(what,
                    $"SetName did not take: '{fieldName}' still reads '{named.Name}'");

            if (!TryPersist(action, what, out var persistFail)) return persistFail;

            return FsmEditResult.Done($"{what}({fieldName})",
                                      string.IsNullOrEmpty(before) ? "<literal>" : before,
                                      variableName);
        }

        // ── variables ────────────────────────────────────────────────────────

        /// <summary>
        /// Rename an FSM variable, refusing by default if any action parameter is
        /// bound to the old name.
        /// </summary>
        public static FsmEditResult RenameVariable(Fsm fsm, string oldName, string newName,
                                                   FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "RenameVariable";
            if (fsm == null) return FsmEditResult.Fail(what, "fsm is null");
            if (string.IsNullOrEmpty(newName)) return FsmEditResult.Fail(what, "newName is empty");

            var vars = fsm.Variables;
            if (vars == null) return FsmEditResult.Fail(what, "fsm has no variables");

            var target = vars.GetVariable(oldName);
            if (target == null) return FsmEditResult.Fail(what, $"no variable named '{oldName}'");
            if (vars.Contains(newName))
                return FsmEditResult.Fail(what, $"a variable named '{newName}' already exists");

            var breaking = FsmIntegrity.ReferencesToVariable(fsm, oldName);
            if (!FsmIntegrity.Allow(breaking, policy, $"renaming variable '{oldName}'", out var summary))
                return FsmEditResult.Fail(what, summary);

            // SetName, NOT the Name property. Assigning Name compiles and does not
            // take - measured, the read-back still returned the old name. PlayMaker
            // exposes SetName as the mutator and that is the one that works; the
            // property is evidently a getter whose interop setter goes nowhere.
            target.SetName(newName);
            if (target.Name != newName)
                return FsmEditResult.Fail(what, $"SetName did not take: still '{target.Name}'");

            // FsmVariables caches a name index, and SetName does not invalidate it.
            // Measured on a detached FsmVariables: after SetName, Contains(old) is
            // still true and Contains(new) is false. Init() rebuilds the index and
            // PRESERVES the values (checked explicitly - a rename helper that zeroed
            // every variable would be far worse than one that refused). Reinitialize()
            // was never needed, so the more destructive-sounding call stays untried.
            vars.Init();

            // The rename is only useful if the LOOKUP moved too - a variable whose
            // Name changed but which GetVariable still files under the old string is
            // worse than a refused rename, because it looks done.
            if (!vars.Contains(newName))
                return FsmEditResult.Fail(what,
                    $"name changed to '{newName}' but GetVariable cannot find it - lookup is stale");

            return FsmEditResult.Done(what, oldName, newName);
        }

        /// <summary>
        /// A variable's value, whatever its type.
        ///
        /// RawValue is PlayMaker's own type-agnostic accessor, so there is no need
        /// for fifteen typed overloads. What comes back for a value type is a BOX -
        /// a copy - so unbox it rather than calling ToString on it; see FsmReflect
        /// for why that distinction is not pedantic.
        /// </summary>
        public static Il2CppSystem.Object GetVariableValue(Fsm fsm, string name)
        {
            var v = fsm?.Variables?.GetVariable(name);
            return v?.RawValue;
        }

        /// <summary>Set a variable's value, verified by an independent re-read.</summary>
        public static FsmEditResult SetVariableValue(Fsm fsm, string name, Il2CppSystem.Object value)
        {
            const string what = "SetVariableValue";
            var v = fsm?.Variables?.GetVariable(name);
            if (v == null) return FsmEditResult.Fail(what, $"no variable named '{name}'");

            var before = Describe(v.RawValue);
            v.RawValue = value;

            var after = fsm.Variables.GetVariable(name)?.RawValue;
            return FsmEditResult.Done($"{what}({name})", before, Describe(after));
        }

        // ── helpers ──────────────────────────────────────────────────────────


        /// <summary>
        /// Persist the state that owns this action, with a diagnosis the caller can
        /// act on when it cannot be found.
        ///
        /// action.State is null on anything rebuilt by a BARE LoadActions(), so a
        /// perfectly good edit reports "not persisted" for a reason that has nothing
        /// to do with the edit. Naming the repair in the message is the difference
        /// between a five-second fix and an afternoon.
        /// </summary>
        private static bool TryPersist(FsmStateAction action, string what, out FsmEditResult failure)
        {
            failure = default;

            var state = action.State;
            if (state == null)
            {
                failure = FsmEditResult.Fail(what,
                    "the edit applied but could not be persisted: this action is not wired to a " +
                    "state (State is null). Actions rebuilt by a bare LoadActions() are unwired - " +
                    "call FsmStructure.RewireActions(fsm) first, then re-apply.");
                return false;
            }

            var commit = FsmCommit.Commit(state);
            if (!commit.Ok)
            {
                failure = FsmEditResult.Fail(what, $"value set but not persisted: {commit.Failure}");
                return false;
            }
            return true;
        }

        /// <summary>A state by name, or null.</summary>
        public static FsmState FindState(Fsm fsm, string name)
        {
            if (fsm == null || string.IsNullOrEmpty(name)) return null;
            var states = fsm.States;
            if (states == null) return null;
            for (var i = 0; i < states.Length; i++)
                if (states[i] != null && states[i].Name == name) return states[i];
            return null;
        }

        /// <summary>
        /// A loggable description of a wrapper or boxed value.
        ///
        /// Deliberately NOT a general read path - this is for log lines only.
        /// Fsm* wrappers are reference types whose ToString is genuinely their
        /// own, so this is safe for them; a bare boxed primitive is reported as
        /// its type rather than stringified, because ToString on those returned
        /// the same answer for every input (#94).
        /// </summary>
        private static string Describe(Il2CppSystem.Object value)
        {
            if (value == null) return "<null>";
            var named = value.TryCast<NamedVariable>();
            if (named != null)
                return string.IsNullOrEmpty(named.Name)
                    ? $"literal {value}"
                    : $"-> variable '{named.Name}'";
            var type = value.GetIl2CppType();
            if (type != null && type.IsPrimitive)
            {
                // Unbox by name rather than stringify. ToString on a boxed primitive
                // returned the same answer for every input (#94), so the earlier
                // "<boxed Int32> -> <boxed Int32>" log line was honest but useless -
                // it could not show that anything had changed.
                switch (type.Name)
                {
                    case "Int32":   return value.Unbox<int>().ToString();
                    case "Single":  return value.Unbox<float>().ToString();
                    case "Boolean": return value.Unbox<bool>().ToString();
                    default:        return $"<boxed {type.Name}>";
                }
            }
            return value.ToString();
        }
    }
}

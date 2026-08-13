using HutongGames.PlayMaker;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace BluePrinceAPI
{
    /// <summary>
    /// Phase 2: adding, removing and replacing ELEMENTS of an FSM's collections.
    ///
    /// ── EACH COLLECTION HAS ITS OWN RULE. MEASURED, NOT ASSUMED. ───────────
    ///
    /// The mechanics are uniform (see FsmArrays) but what has to happen AFTER an
    /// edit is different for every collection, and generalising from one to another
    /// produces silent breakage:
    ///
    ///   states       GetState/HasState read fsm.states directly. NO re-init.
    ///                Verified: removing a state made GetState return null at once;
    ///                adding one made it resolve at once.
    ///
    ///   events       HasEvent and FindEvent are FSM-local and correct. GetEvent is
    ///                NOT - it consults PlayMaker's GLOBAL event registry and still
    ///                returned a removed event, even after InitEvents(). Never use
    ///                GetEvent to ask whether an FSM owns an event.
    ///
    ///   variables    FsmVariables keeps a cached name index that add and remove BOTH
    ///                leave stale. Init() rebuilds it and preserves values.
    ///
    ///   actions      Live in actions[] AND in the serialized actionData blob. An
    ///                edit is provisional until FsmCommit persists it, or the next
    ///                Fsm.Init throws it away.
    ///
    /// Every method below therefore ends with the right follow-up for ITS collection,
    /// so callers do not have to remember four different rules.
    /// </summary>
    public static class FsmStructure
    {
        // ── STATES ───────────────────────────────────────────────────────────

        /// <summary>
        /// Add a state. It must have been constructed against THIS Fsm
        /// (<c>new FsmState(fsm)</c>) - a state carrying another machine's back
        /// reference resolves its actions against the wrong owner.
        /// </summary>
        public static FsmEditResult AddState(Fsm fsm, FsmState state, int index = -1)
        {
            const string what = "AddState";
            if (fsm == null || state == null) return FsmEditResult.Fail(what, "fsm or state is null");
            if (string.IsNullOrEmpty(state.Name)) return FsmEditResult.Fail(what, "state has no name");
            if (fsm.HasState(state.Name))
                return FsmEditResult.Fail(what, $"a state named '{state.Name}' already exists");
            if (state.Fsm == null || state.Fsm.Pointer != fsm.Pointer)
                return FsmEditResult.Fail(what,
                    "state belongs to a different Fsm; construct it with new FsmState(thisFsm)");

            if (state.Transitions == null)
                state.Transitions = FsmArrays.Empty<FsmTransition>();

            var before = fsm.States?.Length ?? 0;
            var at = index < 0 ? before : index;
            var grown = FsmArrays.Insert(fsm.States, at, state);
            if (grown == null) return FsmEditResult.Fail(what, $"index {at} out of range 0..{before}");
            fsm.states = grown;

            if (!fsm.HasState(state.Name))
                return FsmEditResult.Fail(what, "added but HasState cannot see it");
            return FsmEditResult.Done(what, before.ToString(), fsm.States.Length.ToString());
        }

        /// <summary>
        /// Remove a state by name. Refuses by default if any transition or
        /// Fsm.StartState points at it.
        /// </summary>
        public static FsmEditResult RemoveState(Fsm fsm, string name,
                                                FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "RemoveState";
            if (fsm == null) return FsmEditResult.Fail(what, "fsm is null");

            var state = fsm.GetState(name);
            if (state == null) return FsmEditResult.Fail(what, $"no state named '{name}'");

            var breaking = FsmIntegrity.ReferencesToState(fsm, name);
            if (!FsmIntegrity.Allow(breaking, policy, $"removing state '{name}'", out var summary))
                return FsmEditResult.Fail(what, summary);

            var index = FsmArrays.IndexOf(fsm.States, state);
            if (index < 0) return FsmEditResult.Fail(what, "state not found in fsm.states by identity");

            var before = fsm.States.Length;
            var shrunk = FsmArrays.RemoveAt(fsm.States, index);
            if (shrunk == null) return FsmEditResult.Fail(what, "removal produced no array");
            fsm.states = shrunk;

            if (fsm.HasState(name)) return FsmEditResult.Fail(what, "removed but HasState still sees it");
            return FsmEditResult.Done(what, before.ToString(), fsm.States.Length.ToString());
        }

        // ── ACTIONS ──────────────────────────────────────────────────────────

        /// <summary>
        /// Insert an action into a state and persist it.
        ///
        /// Wires the action (Init + Owner) and commits, because an action that is in
        /// actions[] but not in actionData survives exactly until the next Fsm.Init
        /// and then vanishes with no error.
        /// </summary>
        public static FsmEditResult AddAction(FsmState state, FsmStateAction action, int index = -1)
            => AddAction(state, action, out _, index);

        /// <summary>
        /// Insert an action and hand back the one that is actually INSTALLED.
        ///
        /// The action you pass in is not the action that ends up in the state. Commit
        /// reloads, PlayMaker rebuilds from the blob, and the object you constructed is
        /// left orphaned - writes to it succeed and are then serialized over, which is
        /// why the edit methods refuse a stale reference outright.
        ///
        /// So the caller needs the replacement, and asking them to re-fetch
        /// `state.Actions[i]` is a step they can forget. This returns it.
        ///
        ///     FsmStateAction live;
        ///     FsmStructure.AddAction(state, new SendEvent(), out live);
        ///     FsmEdit.ReplaceParam(live, "delay", wrapper);   // works
        ///
        /// <paramref name="installed"/> is null if the add failed, so it is safe to
        /// check the result first and the reference second.
        /// </summary>
        public static FsmEditResult AddAction(FsmState state, FsmStateAction action,
                                              out FsmStateAction installed, int index = -1)
        {
            const string what = "AddAction";
            installed = null;
            if (state == null || action == null) return FsmEditResult.Fail(what, "state or action is null");

            var before = state.Actions?.Length ?? 0;
            var at = index < 0 ? before : index;
            var grown = FsmArrays.Insert(state.Actions, at, action);
            if (grown == null) return FsmEditResult.Fail(what, $"index {at} out of range 0..{before}");
            state.Actions = grown;

            action.Init(state);
            if (action.Owner == null && state.Fsm != null)
            {
                var owner = state.Fsm.GameObject;
                if (owner != null) action.Owner = owner;
            }

            var commit = FsmCommit.Commit(state);
            if (!commit.Ok) return FsmEditResult.Fail(what, $"inserted but not persisted: {commit.Failure}");

            // The replacement sits where the original was inserted. Read it back rather
            // than assuming: if the reload ever changed the ordering, handing out the
            // wrong action would be worse than handing out none.
            var live = state.Actions;
            if (live != null && at >= 0 && at < live.Length) installed = live[at];

            return FsmEditResult.Done(what, before.ToString(), state.Actions.Length.ToString());
        }

        public static FsmEditResult RemoveAction(FsmState state, int index)
        {
            const string what = "RemoveAction";
            if (state == null) return FsmEditResult.Fail(what, "state is null");

            var before = state.Actions?.Length ?? 0;
            var shrunk = FsmArrays.RemoveAt(state.Actions, index);
            if (shrunk == null) return FsmEditResult.Fail(what, $"index {index} out of range 0..{before - 1}");
            state.Actions = shrunk;

            var commit = FsmCommit.Commit(state);
            if (!commit.Ok) return FsmEditResult.Fail(what, $"removed but not persisted: {commit.Failure}");
            return FsmEditResult.Done(what, before.ToString(), state.Actions.Length.ToString());
        }

        public static FsmEditResult ReplaceAction(FsmState state, int index, FsmStateAction action)
            => ReplaceAction(state, index, action, out _);

        /// <summary>
        /// Swap an action and hand back the one that is actually INSTALLED.
        ///
        /// Same reason as <see cref="AddAction(FsmState, FsmStateAction, out FsmStateAction, int)"/>:
        /// commit reloads, so the object passed in is orphaned and the state holds a
        /// rebuilt replacement. Without this the caller has to know to re-fetch
        /// <c>state.Actions[index]</c>, and forgetting is silent until an edit through
        /// the stale reference gets refused.
        ///
        /// <paramref name="installed"/> is null if the replace failed.
        /// </summary>
        public static FsmEditResult ReplaceAction(FsmState state, int index, FsmStateAction action,
                                                  out FsmStateAction installed)
        {
            const string what = "ReplaceAction";
            installed = null;
            if (state == null || action == null) return FsmEditResult.Fail(what, "state or action is null");

            var swapped = FsmArrays.Replace(state.Actions, index, action);
            if (swapped == null) return FsmEditResult.Fail(what, $"index {index} out of range");
            var before = state.Actions[index]?.GetIl2CppType().Name ?? "<null>";
            state.Actions = swapped;

            action.Init(state);
            if (action.Owner == null && state.Fsm != null)
            {
                var owner = state.Fsm.GameObject;
                if (owner != null) action.Owner = owner;
            }

            var commit = FsmCommit.Commit(state);
            if (!commit.Ok) return FsmEditResult.Fail(what, $"replaced but not persisted: {commit.Failure}");

            // Read the replacement back rather than assuming it landed where it was put.
            var live = state.Actions;
            if (live != null && index >= 0 && index < live.Length) installed = live[index];

            return FsmEditResult.Done(what, before, action.GetIl2CppType().Name);
        }

        // ── TRANSITIONS ──────────────────────────────────────────────────────

        /// <summary>
        /// Add a transition. Refuses a target state or event the FSM does not have,
        /// by default - both produce a transition that never fires, silently.
        ///
        /// ── ToState IS NOT WHAT THE FSM FOLLOWS ─────────────────────────────
        ///
        /// `FsmTransition` holds the target twice: `ToState` (+0x18, a name) and
        /// `ToFsmState` (+0x28, a resolved FsmState). Read off the decompiled binary,
        /// `Fsm.DoTransition` uses ONLY the reference and gives up when it is null:
        ///
        ///     lVar3 = *(transition + 0x28);   // ToFsmState
        ///     if (lVar3 == 0) return 0;       // no fallback to the name. It just stops.
        ///
        /// A freshly constructed FsmTransition has that reference null, and `set_ToState`
        /// is a plain field store with no side effect - so setting only the name builds a
        /// transition that is visible everywhere, exports correctly, and CAN NEVER FIRE.
        /// `Fsm.InitData` would fill it in, but nothing here re-inits the FSM.
        ///
        /// This method used to do exactly that, and reported success by the array growing
        /// by one - a count that is just as true for a dead transition as a live one.
        /// Both halves are now set, and the verification reads the REFERENCE back.
        /// </summary>
        public static FsmEditResult AddTransition(Fsm fsm, FsmState state, string eventName,
                                                  string toState,
                                                  FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "AddTransition";
            if (fsm == null || state == null) return FsmEditResult.Fail(what, "fsm or state is null");

            var problems = new System.Collections.Generic.List<FsmReference>();
            if (!fsm.HasState(toState))
                problems.Add(new FsmReference("transition", state.Name ?? "<unnamed>",
                    $"target state '{toState}' does not exist"));
            // HasEvent, NOT GetEvent: GetEvent falls through to the global registry
            // and reports events this FSM does not own.
            if (!fsm.HasEvent(eventName))
                problems.Add(new FsmReference("transition", state.Name ?? "<unnamed>",
                    $"event '{eventName}' is not on this FSM"));
            if (!FsmIntegrity.Allow(problems, policy, $"adding transition on '{eventName}'", out var summary))
                return FsmEditResult.Fail(what, summary);

            // Resolve the target up front. Under a permissive policy HasState may have
            // failed above, in which case this is null and the transition would be dead -
            // so that is reported rather than quietly appended.
            var target = fsm.GetState(toState);

            var t = new FsmTransition();
            t.ToState = toState;
            if (target != null) t.ToFsmState = target;
            var ev = fsm.FindEvent(eventName) ?? FsmEvent.GetFsmEvent(eventName);
            if (ev != null) t.FsmEvent = ev;

            var before = state.Transitions?.Length ?? 0;
            var grown = FsmArrays.Append(state.Transitions, t);
            if (grown == null) return FsmEditResult.Fail(what, "append produced no array");
            state.Transitions = grown;

            // Verify the REFERENCE off the live array. A length check passes for a
            // transition that can never fire, which is the bug this replaced.
            var live = state.Transitions;
            var added = (live != null && live.Length > 0) ? live[live.Length - 1] : null;
            if (added == null)
                return FsmEditResult.Fail(what, "appended but the live array has no last element");

            var addedRef = added.ToFsmState;
            var addedRefName = addedRef == null ? null : addedRef.Name;
            if (!string.Equals(addedRefName, toState, System.StringComparison.Ordinal))
                return FsmEditResult.Fail(what,
                    $"appended with ToState '{added.ToState}' but ToFsmState is " +
                    $"'{addedRefName ?? "<null>"}' - Fsm.DoTransition would not follow it");

            return FsmEditResult.Done(what, before.ToString(), state.Transitions.Length.ToString());
        }

        public static FsmEditResult RemoveTransition(FsmState state, int index)
        {
            const string what = "RemoveTransition";
            if (state == null) return FsmEditResult.Fail(what, "state is null");

            var before = state.Transitions?.Length ?? 0;
            var shrunk = FsmArrays.RemoveAt(state.Transitions, index);
            if (shrunk == null) return FsmEditResult.Fail(what, $"index {index} out of range 0..{before - 1}");
            state.Transitions = shrunk;
            return FsmEditResult.Done(what, before.ToString(), state.Transitions.Length.ToString());
        }

        /// <summary>
        /// Point an EXISTING transition at a different state, found by its event name.
        ///
        /// NOT remove-then-add. Two transitions on one event leaves which one wins
        /// undefined, and remove/add reorders the array - PlayMaker evaluates
        /// transitions in order, so reordering is a behaviour change even when the set
        /// is identical. This rewrites one field and touches nothing else.
        ///
        /// ── A TRANSITION IS STORED TWICE, AND THE STRING IS THE DECORATIVE HALF ──
        ///
        /// `FsmTransition` carries `ToState` (a name) AND `ToFsmState` (a resolved
        /// FsmState reference that `Fsm.InitData` fills in at init). Runtime follows the
        /// REFERENCE. Writing only the string therefore does nothing at all, and reads
        /// back perfectly - measured, after shipping exactly that bug:
        ///
        ///     ToState    = Cavern Room     <- what we wrote, and what we read back
        ///     ToFsmState = FsmState 'Tomb' <- what the FSM actually used
        ///
        /// So both are written here, and the VERIFICATION below checks the reference
        /// rather than the string. Re-reading the field you just wrote is not a check.
        ///
        /// This is the same shape as the actions/actionData duality FsmCommit exists for -
        /// a live copy and a second copy that wins - just on a different collection.
        ///
        /// NO COMMIT, though. FsmCommit persists actions into the serialized actionData
        /// blob; transitions have no blob, so once both halves agree there is nothing
        /// further to persist.
        ///
        /// (An earlier version of this comment excused AddTransition from the same
        /// treatment on the grounds that "init fills the reference in". That was invented,
        /// not measured, and it was wrong - AddTransition had the identical bug and now
        /// sets both halves too.)
        ///
        /// The transition keeps its own FsmEvent: only the target changes.
        /// </summary>
        public static FsmEditResult ChangeTransition(Fsm fsm, FsmState state, string eventName,
                                                     string toState,
                                                     FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "ChangeTransition";
            if (fsm == null || state == null) return FsmEditResult.Fail(what, "fsm or state is null");
            if (string.IsNullOrEmpty(eventName)) return FsmEditResult.Fail(what, "eventName is empty");
            if (string.IsNullOrEmpty(toState)) return FsmEditResult.Fail(what, "toState is empty");

            var transitions = state.Transitions;
            if (transitions == null || transitions.Length == 0)
                return FsmEditResult.Fail(what, $"state '{state.Name ?? "<unnamed>"}' has no transitions");

            var index   = -1;
            var matches = 0;
            for (var i = 0; i < transitions.Length; i++)
            {
                var t = transitions[i];
                if (t == null) continue;
                if (!string.Equals(t.EventName, eventName, System.StringComparison.Ordinal)) continue;
                matches++;
                if (index < 0) index = i;
            }

            if (index < 0)
                return FsmEditResult.Fail(what,
                    $"state '{state.Name ?? "<unnamed>"}' has no transition on event '{eventName}'");

            var problems = new System.Collections.Generic.List<FsmReference>();
            if (!fsm.HasState(toState))
                problems.Add(new FsmReference("transition", state.Name ?? "<unnamed>",
                    $"target state '{toState}' does not exist"));
            // Ambiguity is worth surfacing rather than silently taking the first: only
            // one of the duplicates would be retargeted, and which one fires is the
            // very thing that is undefined.
            if (matches > 1)
                problems.Add(new FsmReference("transition", state.Name ?? "<unnamed>",
                    $"{matches} transitions share event '{eventName}'; only the first would change"));
            if (!FsmIntegrity.Allow(problems, policy, $"changing transition on '{eventName}'", out var summary))
                return FsmEditResult.Fail(what, summary);

            // Resolve the target BEFORE writing. Without this the reference half stays
            // pointing at the old state and the edit is inert.
            var target = fsm.GetState(toState);
            if (target == null)
                return FsmEditResult.Fail(what,
                    $"'{toState}' passed the HasState check but GetState returned null");

            var before = transitions[index].ToState;
            transitions[index].ToState    = toState;
            transitions[index].ToFsmState = target;

            // VERIFY THE REFERENCE, not the string. Re-reading ToState would pass even
            // when nothing changed for the FSM, which is how this shipped broken once.
            // Read off the LIVE array rather than the local, so a copy-on-read property
            // is caught here rather than silently doing nothing.
            var live = state.Transitions;
            var t2   = (live != null && index < live.Length) ? live[index] : null;
            if (t2 == null)
                return FsmEditResult.Fail(what, "transition vanished from the live array");

            var afterName = t2.ToState;
            var afterRef  = t2.ToFsmState;
            var afterRefName = afterRef == null ? null : afterRef.Name;

            if (!string.Equals(afterName, toState, System.StringComparison.Ordinal))
                return FsmEditResult.Fail(what,
                    $"wrote '{toState}' but ToState reads back as '{afterName ?? "<null>"}'");
            if (!string.Equals(afterRefName, toState, System.StringComparison.Ordinal))
                return FsmEditResult.Fail(what,
                    $"ToState is '{afterName}' but the resolved ToFsmState is " +
                    $"'{afterRefName ?? "<null>"}' - the FSM would still go there");

            return FsmEditResult.Done(what, before ?? "<null>", afterRefName);
        }

        // ── EVENTS ───────────────────────────────────────────────────────────

        /// <summary>Add an event to the FSM's own event table.</summary>
        public static FsmEditResult AddEvent(Fsm fsm, string name)
        {
            const string what = "AddEvent";
            if (fsm == null) return FsmEditResult.Fail(what, "fsm is null");
            if (string.IsNullOrEmpty(name)) return FsmEditResult.Fail(what, "name is empty");
            if (fsm.HasEvent(name)) return FsmEditResult.Fail(what, $"event '{name}' already on this FSM");

            var ev = FsmEvent.GetFsmEvent(name) ?? new FsmEvent(name);
            var before = fsm.Events?.Length ?? 0;
            var grown = FsmArrays.Append(fsm.Events, ev);
            if (grown == null) return FsmEditResult.Fail(what, "append produced no array");
            fsm.events = grown;

            if (!fsm.HasEvent(name)) return FsmEditResult.Fail(what, "added but HasEvent cannot see it");
            return FsmEditResult.Done(what, before.ToString(), fsm.Events.Length.ToString());
        }

        /// <summary>
        /// Remove an event from this FSM's table. Refuses by default if a transition
        /// still fires on it.
        ///
        /// The event itself is NOT destroyed - PlayMaker's registry is global and
        /// other FSMs may use the same name. This removes the FSM's claim to it, and
        /// verification uses HasEvent for exactly that reason.
        /// </summary>
        public static FsmEditResult RemoveEvent(Fsm fsm, string name,
                                                FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "RemoveEvent";
            if (fsm == null) return FsmEditResult.Fail(what, "fsm is null");
            if (!fsm.HasEvent(name)) return FsmEditResult.Fail(what, $"event '{name}' is not on this FSM");

            var breaking = FsmIntegrity.ReferencesToEvent(fsm, name);
            if (!FsmIntegrity.Allow(breaking, policy, $"removing event '{name}'", out var summary))
                return FsmEditResult.Fail(what, summary);

            var events = fsm.Events;
            var index = -1;
            for (var i = 0; i < events.Length; i++)
                if (events[i] != null && events[i].Name == name) { index = i; break; }
            if (index < 0) return FsmEditResult.Fail(what, "not found in fsm.events");

            var before = events.Length;
            var shrunk = FsmArrays.RemoveAt(events, index);
            if (shrunk == null) return FsmEditResult.Fail(what, "removal produced no array");
            fsm.events = shrunk;

            if (fsm.HasEvent(name)) return FsmEditResult.Fail(what, "removed but HasEvent still sees it");
            return FsmEditResult.Done(what, before.ToString(), fsm.Events.Length.ToString());
        }

        // ── VARIABLES ────────────────────────────────────────────────────────

        /// <summary>
        /// Add a variable, routing it to whichever typed array matches its type.
        ///
        /// Dispatch is by REFLECTION over FsmVariables' own array properties rather
        /// than a fifteen-case switch. That is not cleverness for its own sake: the
        /// switch would silently not cover a type it had not been taught, and
        /// "variable added, cannot be found" is the failure that costs an afternoon.
        /// Reflection covers every array PlayMaker declares, including any this code
        /// has never heard of.
        /// </summary>
        public static FsmEditResult AddVariable(Fsm fsm, NamedVariable variable)
        {
            const string what = "AddVariable";
            if (fsm == null || variable == null) return FsmEditResult.Fail(what, "fsm or variable is null");
            var vars = fsm.Variables;
            if (vars == null) return FsmEditResult.Fail(what, "fsm has no FsmVariables");
            if (string.IsNullOrEmpty(variable.Name)) return FsmEditResult.Fail(what, "variable has no name");
            if (vars.Contains(variable.Name))
                return FsmEditResult.Fail(what, $"a variable named '{variable.Name}' already exists");

            var prop = FindArrayPropertyFor(vars, variable);
            if (prop == null)
                return FsmEditResult.Fail(what,
                    $"no FsmVariables array accepts a {variable.GetIl2CppType().Name}");

            var current = prop.GetValue(vars)?.TryCast<Il2CppSystem.Array>();
            var length  = current?.Length ?? 0;
            var grown   = Il2CppSystem.Array.CreateInstance(
                              prop.PropertyType.GetElementType(), length + 1);
            for (var i = 0; i < length; i++) grown.SetValue(current.GetValue(i), i);
            grown.SetValue(variable, length);
            prop.SetValue(vars, grown);

            // Add leaves the cached name index stale - measured, both ways.
            vars.Init();

            if (!vars.Contains(variable.Name))
                return FsmEditResult.Fail(what, "added but GetVariable cannot find it after Init()");
            return FsmEditResult.Done($"{what}({variable.Name})", length.ToString(), (length + 1).ToString());
        }

        /// <summary>
        /// Remove a variable by name. Refuses by default if any action parameter is
        /// bound to it.
        /// </summary>
        public static FsmEditResult RemoveVariable(Fsm fsm, string name,
                                                   FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "RemoveVariable";
            if (fsm == null) return FsmEditResult.Fail(what, "fsm is null");
            var vars = fsm.Variables;
            if (vars == null) return FsmEditResult.Fail(what, "fsm has no FsmVariables");

            var variable = vars.GetVariable(name);
            if (variable == null) return FsmEditResult.Fail(what, $"no variable named '{name}'");

            var breaking = FsmIntegrity.ReferencesToVariable(fsm, name);
            if (!FsmIntegrity.Allow(breaking, policy, $"removing variable '{name}'", out var summary))
                return FsmEditResult.Fail(what, summary);

            var prop = FindArrayPropertyFor(vars, variable);
            if (prop == null) return FsmEditResult.Fail(what, "no matching FsmVariables array");

            var current = prop.GetValue(vars)?.TryCast<Il2CppSystem.Array>();
            if (current == null) return FsmEditResult.Fail(what, "array is null");

            var index = -1;
            for (var i = 0; i < current.Length; i++)
            {
                var element = current.GetValue(i)?.TryCast<NamedVariable>();
                if (element != null && element.Name == name) { index = i; break; }
            }
            if (index < 0) return FsmEditResult.Fail(what, "not found in its typed array");

            var before  = current.Length;
            var shrunk  = Il2CppSystem.Array.CreateInstance(
                              prop.PropertyType.GetElementType(), before - 1);
            for (var i = 0; i < index; i++)          shrunk.SetValue(current.GetValue(i), i);
            for (var i = index + 1; i < before; i++) shrunk.SetValue(current.GetValue(i), i - 1);
            prop.SetValue(vars, shrunk);

            vars.Init();

            if (vars.Contains(name))
                return FsmEditResult.Fail(what, "removed but GetVariable still finds it after Init()");
            return FsmEditResult.Done($"{what}({name})", before.ToString(), (before - 1).ToString());
        }

        // ── REPAIR ───────────────────────────────────────────────────────────

        /// <summary>
        /// Re-wire every action to its owning state.
        ///
        /// A BARE FsmState.LoadActions() rebuilds actions[] from actionData as NEW
        /// objects whose State, Fsm and Owner are all null. A full Fsm.Init does wire
        /// them, so this only bites when LoadActions is called on its own - which is
        /// exactly what a caller does to verify that an edit persisted.
        ///
        /// Unwired actions are not merely untidy: every persist path resolves the
        /// owning state through action.State, so an edit to one cannot be committed,
        /// and PmtSpawn-style actions that read Owner would misbehave if the FSM ran.
        ///
        /// Cheap and idempotent - safe to call after any reload.
        /// </summary>
        public static int RewireActions(Fsm fsm)
        {
            if (fsm == null) return 0;
            var states = fsm.States;
            if (states == null) return 0;

            var owner = fsm.GameObject;
            var wired = 0;

            for (var s = 0; s < states.Length; s++)
            {
                var state = states[s];
                if (state == null) continue;
                var actions = state.Actions;
                if (actions == null) continue;

                for (var a = 0; a < actions.Length; a++)
                {
                    var action = actions[a];
                    if (action == null) continue;
                    action.Init(state);
                    if (action.Owner == null && owner != null) action.Owner = owner;
                    wired++;
                }
            }
            return wired;
        }

        /// <summary>
        /// The FsmVariables array property whose element type matches this variable.
        /// </summary>
        private static Il2CppSystem.Reflection.PropertyInfo FindArrayPropertyFor(
            FsmVariables vars, NamedVariable variable)
        {
            var wanted = variable.GetIl2CppType();
            var props  = vars.GetIl2CppType().GetProperties(
                Il2CppSystem.Reflection.BindingFlags.Instance
              | Il2CppSystem.Reflection.BindingFlags.Public);

            for (var i = 0; i < props.Length; i++)
            {
                var pt = props[i].PropertyType;
                if (pt == null || !pt.IsArray) continue;
                var element = pt.GetElementType();
                if (element != null && element.FullName == wanted.FullName) return props[i];
            }
            return null;
        }
    }
}

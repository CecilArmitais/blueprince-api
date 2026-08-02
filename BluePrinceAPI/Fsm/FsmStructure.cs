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

            var t = new FsmTransition();
            t.ToState = toState;
            var ev = fsm.FindEvent(eventName) ?? FsmEvent.GetFsmEvent(eventName);
            if (ev != null) t.FsmEvent = ev;

            var before = state.Transitions?.Length ?? 0;
            var grown = FsmArrays.Append(state.Transitions, t);
            if (grown == null) return FsmEditResult.Fail(what, "append produced no array");
            state.Transitions = grown;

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

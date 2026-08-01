using System.Collections.Generic;
using HutongGames.PlayMaker;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace BluePrinceAPI
{
    /// <summary>
    /// Phase 3: whole-collection read, replace, and copy BETWEEN FSMs.
    ///
    /// ── WHAT PLAYMAKER ALREADY DOES, MEASURED ─────────────────────────────
    ///
    /// Most of the deep-copy work is already written; the job here is ownership and
    /// integrity, not data. Established by probing before any of this was designed:
    ///
    ///   new FsmState(existing)   a genuine DEEP copy - actions, transitions and
    ///                            actionData all come back as INDEPENDENT objects.
    ///                            But its Fsm back-reference still points at the
    ///                            SOURCE machine, which is the whole problem.
    ///
    ///   CopyActionData(other)    works across FSMs and preserves parameter values.
    ///                            Leaves Actions empty until LoadActions(), and the
    ///                            rebuilt actions come back unwired (State null).
    ///
    ///   NamedVariable.Clone()    independent copy, name and value preserved.
    ///
    ///   ApplyVariableValues()    NOT a copy. It THREW NullReferenceException against
    ///                            an empty target - it overwrites values across a
    ///                            MATCHING variable set (template-override semantics)
    ///                            and cannot introduce variables. Do not reach for it
    ///                            because the name sounds right.
    ///
    /// ── SHALLOW COPY IS THE HAZARD, SO IT IS NOT OFFERED ──────────────────
    ///
    /// Assigning a source state into another FSM's array would compile, run, and
    /// leave two machines sharing one object - editing either silently edits both.
    /// Every copy here is deep, and the shared-object case is unreachable rather
    /// than merely discouraged.
    /// </summary>
    public static class FsmCopy
    {
        // ── COPY ACROSS FSMs ─────────────────────────────────────────────────

        /// <summary>
        /// Deep-copy a state into another FSM.
        ///
        /// Re-parents the copy (its Fsm, and every action's State/Fsm/Owner), because
        /// the copy constructor leaves all of them pointing at the source. An action
        /// whose Owner is another room's GameObject is the kind of cross-wiring that
        /// works in testing and fails in a way nobody can trace.
        ///
        /// Refuses by default when the copy's transitions name states the TARGET does
        /// not have - a transition that resolves in the source and dangles in the
        /// destination is silent, and copying states one at a time makes it common.
        /// Copy the whole set, or pass Force and fix the targets afterwards.
        /// </summary>
        public static FsmEditResult CopyState(Fsm target, FsmState source, string newName = null,
                                              FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "CopyState";
            if (target == null || source == null) return FsmEditResult.Fail(what, "target or source is null");

            var name = string.IsNullOrEmpty(newName) ? source.Name : newName;
            if (string.IsNullOrEmpty(name)) return FsmEditResult.Fail(what, "source state has no name");
            if (target.HasState(name))
                return FsmEditResult.Fail(what, $"target already has a state named '{name}'");

            var copy = new FsmState(source);
            copy.Name = name;

            // The copy constructor leaves Fsm pointing at the SOURCE machine.
            copy.Fsm = target;
            if (copy.Transitions == null) copy.Transitions = FsmArrays.Empty<FsmTransition>();

            // Dangling transitions, judged against the TARGET's states.
            var dangling = new List<FsmReference>();
            for (var i = 0; i < copy.Transitions.Length; i++)
            {
                var t = copy.Transitions[i];
                if (t == null) continue;
                if (!target.HasState(t.ToState))
                    dangling.Add(new FsmReference("transition", name,
                        $"on '{t.EventName}' -> '{t.ToState}', which the target does not have"));
                if (!string.IsNullOrEmpty(t.EventName) && !target.HasEvent(t.EventName))
                    dangling.Add(new FsmReference("transition", name,
                        $"event '{t.EventName}' is not on the target FSM"));
            }
            if (!FsmIntegrity.Allow(dangling, policy, $"copying state '{name}'", out var summary))
                return FsmEditResult.Fail(what, summary);

            var added = FsmStructure.AddState(target, copy);
            if (!added.Ok) return FsmEditResult.Fail(what, added.Failure);

            // Actions came across via actionData; materialise and re-parent them.
            copy.LoadActions();
            RewireState(copy, target);
            var commit = FsmCommit.Commit(copy);
            if (!commit.Ok) return FsmEditResult.Fail(what, $"copied but not persisted: {commit.Failure}");

            return FsmEditResult.Done($"{what}({source.Name})", source.Name,
                                      $"{name} [{copy.Actions.Length} action(s)]");
        }

        /// <summary>
        /// Copy every state of one FSM into another, then resolve transitions among
        /// the copied set.
        ///
        /// Two passes on purpose. Copying state-by-state would refuse or dangle on any
        /// transition pointing at a sibling not yet copied, which for a real graph is
        /// most of them - the set only becomes internally consistent once all of it is
        /// present. Events are brought over first for the same reason.
        /// </summary>
        public static List<FsmEditResult> CopyAllStates(Fsm target, Fsm source,
                                                        FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            var results = new List<FsmEditResult>();
            if (target == null || source == null)
            {
                results.Add(FsmEditResult.Fail("CopyAllStates", "target or source is null"));
                return results;
            }

            results.AddRange(CopyEvents(target, source));

            var states = source.States;
            if (states == null) return results;

            // Pass 1: every state, with integrity deferred - the set is incomplete
            // until the last one lands, so judging each in isolation is wrong.
            for (var i = 0; i < states.Length; i++)
            {
                if (states[i] == null) continue;
                results.Add(CopyState(target, states[i], null, FsmIntegrityPolicy.Force));
            }

            // Pass 2: judge the finished set, and report rather than silently accept.
            if (policy == FsmIntegrityPolicy.Refuse)
            {
                var broken = new List<FsmReference>();
                var copied = target.States;
                for (var i = 0; i < copied.Length; i++)
                {
                    var st = copied[i];
                    if (st?.Transitions == null) continue;
                    for (var t = 0; t < st.Transitions.Length; t++)
                    {
                        var tr = st.Transitions[t];
                        if (tr == null || target.HasState(tr.ToState)) continue;
                        broken.Add(new FsmReference("transition", st.Name,
                            $"on '{tr.EventName}' -> '{tr.ToState}' still unresolved after the copy"));
                    }
                }
                if (broken.Count > 0)
                {
                    FsmIntegrity.Allow(broken, FsmIntegrityPolicy.Refuse, "the copied state set", out var s);
                    results.Add(FsmEditResult.Fail("CopyAllStates", s));
                }
            }
            return results;
        }

        /// <summary>
        /// Copy one state's actions onto another, replacing whatever it had.
        ///
        /// Uses PlayMaker's own CopyActionData, which carries parameter values and
        /// works across FSMs. The reload and re-wire afterwards are not optional:
        /// CopyActionData populates the blob, and until LoadActions runs the target
        /// still reports its OLD actions.
        /// </summary>
        public static FsmEditResult CopyActions(FsmState target, FsmState source)
        {
            const string what = "CopyActions";
            if (target == null || source == null) return FsmEditResult.Fail(what, "target or source is null");

            var before = target.Actions?.Length ?? 0;
            target.CopyActionData(source);
            target.LoadActions();
            RewireState(target, target.Fsm);

            var commit = FsmCommit.Commit(target);
            if (!commit.Ok) return FsmEditResult.Fail(what, $"copied but not persisted: {commit.Failure}");

            return FsmEditResult.Done($"{what}({source.Name} -> {target.Name})",
                                      before.ToString(), (target.Actions?.Length ?? 0).ToString());
        }

        /// <summary>
        /// Copy variables into another FSM, cloning each so the two never share.
        ///
        /// Built on Clone + AddVariable rather than ApplyVariableValues, which is not
        /// a copy at all - it threw against an empty target and cannot introduce
        /// variables. Existing names are skipped rather than overwritten: silently
        /// replacing a target's variable would change behaviour the caller never
        /// asked about.
        /// </summary>
        public static List<FsmEditResult> CopyVariables(Fsm target, Fsm source)
        {
            var results = new List<FsmEditResult>();
            if (target?.Variables == null || source?.Variables == null)
            {
                results.Add(FsmEditResult.Fail("CopyVariables", "target or source has no variables"));
                return results;
            }

            var all = source.Variables.GetAllNamedVariables();
            if (all == null) return results;

            for (var i = 0; i < all.Length; i++)
            {
                var v = all[i];
                if (v == null || string.IsNullOrEmpty(v.Name)) continue;
                if (target.Variables.Contains(v.Name))
                {
                    results.Add(FsmEditResult.Fail($"CopyVariables({v.Name})",
                        "target already has a variable with this name; skipped"));
                    continue;
                }

                var clone = v.Clone();
                if (clone == null)
                {
                    results.Add(FsmEditResult.Fail($"CopyVariables({v.Name})", "Clone returned null"));
                    continue;
                }
                results.Add(FsmStructure.AddVariable(target, clone));
            }
            return results;
        }

        /// <summary>Copy any events the target does not already have.</summary>
        public static List<FsmEditResult> CopyEvents(Fsm target, Fsm source)
        {
            var results = new List<FsmEditResult>();
            if (target == null || source?.Events == null) return results;

            for (var i = 0; i < source.Events.Length; i++)
            {
                var ev = source.Events[i];
                if (ev == null || string.IsNullOrEmpty(ev.Name)) continue;
                if (target.HasEvent(ev.Name)) continue;
                results.Add(FsmStructure.AddEvent(target, ev.Name));
            }
            return results;
        }

        // ── WHOLE-ARRAY REPLACE ──────────────────────────────────────────────

        /// <summary>
        /// Replace the whole state array, validating first.
        ///
        /// Checks every state belongs to this FSM and that StartState survives -
        /// an Fsm whose start state is not in its own array does not throw, it just
        /// never runs.
        /// </summary>
        public static FsmEditResult ReplaceStates(Fsm fsm, Il2CppReferenceArray<FsmState> states,
                                                  FsmIntegrityPolicy policy = FsmIntegrityPolicy.Refuse)
        {
            const string what = "ReplaceStates";
            if (fsm == null) return FsmEditResult.Fail(what, "fsm is null");
            if (states == null) return FsmEditResult.Fail(what, "states is null; pass an empty array instead");

            var problems = new List<FsmReference>();
            var startSurvives = string.IsNullOrEmpty(fsm.StartState);
            for (var i = 0; i < states.Length; i++)
            {
                var st = states[i];
                if (st == null) { problems.Add(new FsmReference("state", $"[{i}]", "is null")); continue; }
                if (st.Fsm == null || st.Fsm.Pointer != fsm.Pointer)
                    problems.Add(new FsmReference("state", st.Name ?? $"[{i}]",
                        "belongs to a different Fsm; deep-copy it with CopyState first"));
                if (st.Name == fsm.StartState) startSurvives = true;
            }
            if (!startSurvives)
                problems.Add(new FsmReference("startState", fsm.name ?? "<fsm>",
                    $"StartState '{fsm.StartState}' is not in the replacement set"));

            if (!FsmIntegrity.Allow(problems, policy, "replacing the state array", out var summary))
                return FsmEditResult.Fail(what, summary);

            var before = fsm.States?.Length ?? 0;
            fsm.states = states;
            return FsmEditResult.Done(what, before.ToString(), states.Length.ToString());
        }

        /// <summary>Replace a state's whole action array, then persist it.</summary>
        public static FsmEditResult ReplaceActions(FsmState state, Il2CppReferenceArray<FsmStateAction> actions)
        {
            const string what = "ReplaceActions";
            if (state == null) return FsmEditResult.Fail(what, "state is null");
            if (actions == null) return FsmEditResult.Fail(what, "actions is null; pass an empty array instead");

            var before = state.Actions?.Length ?? 0;
            state.Actions = actions;
            RewireState(state, state.Fsm);

            var commit = FsmCommit.Commit(state);
            if (!commit.Ok) return FsmEditResult.Fail(what, $"replaced but not persisted: {commit.Failure}");
            return FsmEditResult.Done(what, before.ToString(), actions.Length.ToString());
        }

        // ── helpers ──────────────────────────────────────────────────────────

        /// <summary>Point every action on a state at that state, and at its owner.</summary>
        private static void RewireState(FsmState state, Fsm owner)
        {
            if (state?.Actions == null) return;
            var go = owner?.GameObject;
            for (var i = 0; i < state.Actions.Length; i++)
            {
                var action = state.Actions[i];
                if (action == null) continue;
                action.Init(state);
                if (action.Owner == null && go != null) action.Owner = go;
            }
        }

        /// <summary>True when every result in a batch succeeded.</summary>
        public static bool AllOk(List<FsmEditResult> results)
        {
            if (results == null) return false;
            for (var i = 0; i < results.Count; i++)
                if (!results[i].Ok) return false;
            return true;
        }
    }
}

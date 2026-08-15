using System.Collections.Generic;
using HutongGames.PlayMaker;

namespace BluePrinceAPI.FsmTools
{
    /// <summary>
    /// What an edit does when it would leave a dangling reference.
    /// </summary>
    public enum FsmIntegrityPolicy
    {
        /// <summary>
        /// Refuse the edit and warn, naming every reference that would break.
        /// The default, because every one of these failures is silent at runtime:
        /// a transition to a state that no longer exists does not throw, it simply
        /// never fires.
        /// </summary>
        Refuse,

        /// <summary>
        /// Proceed anyway and leave the references hanging. Reported, never
        /// silent. Legitimate when the caller is mid-way through a larger
        /// restructure and will fix the other end next.
        /// </summary>
        Force,
    }

    /// <summary>One place a name is referenced from.</summary>
    public readonly struct FsmReference
    {
        public FsmReference(string kind, string where, string detail)
        {
            Kind   = kind;
            Where  = where;
            Detail = detail;
        }

        /// <summary>transition / startState / actionParam / eventTable</summary>
        public string Kind   { get; }

        /// <summary>Human-locatable position - state name, or state+action.</summary>
        public string Where  { get; }

        public string Detail { get; }

        public override string ToString() => $"{Kind} @ {Where}: {Detail}";
    }

    /// <summary>
    /// Finds everything that refers to a name, so an edit can say what it would
    /// break BEFORE breaking it.
    ///
    /// PlayMaker binds by NAME in three places, and none of them is checked at
    /// runtime:
    ///   - a transition names its target state as a string
    ///   - Fsm.StartState names a state as a string
    ///   - an action parameter with a non-empty NamedVariable.Name is a reference
    ///     to an FSM variable rather than a literal
    ///
    /// Rename or remove one end and the other end keeps a name that resolves to
    /// nothing. There is no exception; the transition just never fires and the
    /// parameter silently reads its default.
    /// </summary>
    public static class FsmIntegrity
    {
        /// <summary>Everything that would break if this state were renamed or removed.</summary>
        public static List<FsmReference> ReferencesToState(Fsm fsm, string stateName)
        {
            var found = new List<FsmReference>();
            if (fsm == null || string.IsNullOrEmpty(stateName)) return found;

            if (fsm.StartState == stateName)
                found.Add(new FsmReference("startState", fsm.name ?? "<fsm>",
                                           $"Fsm.StartState is '{stateName}'"));

            var states = fsm.States;
            if (states != null)
                for (var i = 0; i < states.Length; i++)
                {
                    var st = states[i];
                    if (st == null) continue;
                    var trans = st.Transitions;
                    if (trans == null) continue;
                    for (var t = 0; t < trans.Length; t++)
                    {
                        if (trans[t] == null || trans[t].ToState != stateName) continue;
                        found.Add(new FsmReference("transition", st.Name ?? "<unnamed>",
                            $"on '{trans[t].EventName}' -> '{stateName}'"));
                    }
                }

            var globals = fsm.GlobalTransitions;
            if (globals != null)
                for (var t = 0; t < globals.Length; t++)
                {
                    if (globals[t] == null || globals[t].ToState != stateName) continue;
                    found.Add(new FsmReference("transition", "<global>",
                        $"on '{globals[t].EventName}' -> '{stateName}'"));
                }

            return found;
        }

        /// <summary>
        /// Every action parameter bound to this variable by name.
        ///
        /// Walks wrapper parameters AND wrapper arrays - FsmFloat[] weights is as
        /// capable of holding a variable reference as a lone FsmFloat, and the
        /// coverage sweep found 1133 array fields, so skipping them would miss a
        /// real slice of the graph.
        /// </summary>
        public static List<FsmReference> ReferencesToVariable(Fsm fsm, string variableName)
        {
            var found = new List<FsmReference>();
            if (fsm == null || string.IsNullOrEmpty(variableName)) return found;

            var states = fsm.States;
            if (states == null) return found;

            for (var i = 0; i < states.Length; i++)
            {
                var st = states[i];
                if (st == null) continue;
                var acts = st.Actions;
                if (acts == null) continue;

                for (var a = 0; a < acts.Length; a++)
                {
                    var act = acts[a];
                    if (act == null) continue;
                    var actName = act.GetIl2CppType().Name;
                    var fields  = FsmReflect.Fields(act);

                    for (var x = 0; x < fields.Length; x++)
                    {
                        var p = fields[x];
                        if (!p.IsWrapper) continue;

                        var raw = FsmReflect.ReadRaw(act, p);
                        if (raw == null) continue;

                        if (!p.IsArray)
                        {
                            if (BoundTo(raw, variableName))
                                found.Add(new FsmReference("actionParam",
                                    $"{st.Name}/{actName}", $".{p.Name}"));
                            continue;
                        }

                        var arr = raw.TryCast<Il2CppSystem.Array>();
                        if (arr == null) continue;
                        for (var e = 0; e < arr.Length; e++)
                        {
                            var element = arr.GetValue(e);
                            if (element == null) continue;
                            if (BoundTo(element, variableName))
                                found.Add(new FsmReference("actionParam",
                                    $"{st.Name}/{actName}", $".{p.Name}[{e}]"));
                        }
                    }
                }
            }
            return found;
        }

        /// <summary>Transitions that fire on this event.</summary>
        public static List<FsmReference> ReferencesToEvent(Fsm fsm, string eventName)
        {
            var found = new List<FsmReference>();
            if (fsm == null || string.IsNullOrEmpty(eventName)) return found;

            var states = fsm.States;
            if (states != null)
                for (var i = 0; i < states.Length; i++)
                {
                    var st = states[i];
                    if (st == null) continue;
                    var trans = st.Transitions;
                    if (trans == null) continue;
                    for (var t = 0; t < trans.Length; t++)
                    {
                        if (trans[t] == null || trans[t].EventName != eventName) continue;
                        found.Add(new FsmReference("transition", st.Name ?? "<unnamed>",
                            $"on '{eventName}' -> '{trans[t].ToState}'"));
                    }
                }

            var globals = fsm.GlobalTransitions;
            if (globals != null)
                for (var t = 0; t < globals.Length; t++)
                {
                    if (globals[t] == null || globals[t].EventName != eventName) continue;
                    found.Add(new FsmReference("transition", "<global>",
                        $"on '{eventName}' -> '{globals[t].ToState}'"));
                }

            return found;
        }

        /// <summary>
        /// Is this wrapper a reference to the named variable?
        ///
        /// A NamedVariable with a non-empty Name is a REFERENCE; with an empty
        /// Name it is a literal holding its own value. That single distinction is
        /// what separates "this action reads variable X" from "this action
        /// contains the number 3", and flattening it is how a JSON round trip
        /// silently turns every reference into a frozen constant.
        /// </summary>
        private static bool BoundTo(Il2CppSystem.Object wrapper, string variableName)
        {
            var named = wrapper.TryCast<NamedVariable>();
            if (named != null)
            {
                var n = named.Name;
                return !string.IsNullOrEmpty(n) && n == variableName;
            }

            // FsmOwnerDefault is NOT a NamedVariable - it is a wrapper AROUND one,
            // holding an FsmGameObject that may itself be variable-bound. Measured:
            // TryCast<NamedVariable> on it fails, so a scan that stopped at the cast
            // would silently miss every "use this GameObject variable as the owner"
            // binding in the game. Those are common - it is the default shape of
            // every action that acts on something other than its own owner.
            var owner = wrapper.TryCast<FsmOwnerDefault>();
            if (owner?.GameObject != null)
            {
                var n = owner.GameObject.Name;
                return !string.IsNullOrEmpty(n) && n == variableName;
            }

            return false;
        }

        /// <summary>
        /// Apply the policy to a set of would-be-broken references.
        /// Returns whether the caller should proceed.
        /// </summary>
        public static bool Allow(List<FsmReference> breaking, FsmIntegrityPolicy policy,
                                 string what, out string summary)
        {
            summary = null;
            if (breaking == null || breaking.Count == 0) return true;

            var sb = new System.Text.StringBuilder();
            sb.Append($"{what} would leave {breaking.Count} dangling reference(s):");
            for (var i = 0; i < breaking.Count && i < 20; i++)
                sb.Append($"\n    {breaking[i]}");
            if (breaking.Count > 20) sb.Append($"\n    ... and {breaking.Count - 20} more");
            summary = sb.ToString();

            if (policy == FsmIntegrityPolicy.Force)
            {
                Plugin.Logger?.LogWarning($"FsmIntegrity: FORCED. {summary}");
                return true;
            }

            Plugin.Logger?.LogWarning($"FsmIntegrity: REFUSED. {summary}\n" +
                "    Pass FsmIntegrityPolicy.Force to proceed and leave them hanging.");
            return false;
        }
    }
}

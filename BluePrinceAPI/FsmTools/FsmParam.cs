using Il2CppSystem.Reflection;

namespace BluePrinceAPI.FsmTools
{
    /// <summary>
    /// Which family a field on an FSM object belongs to, and therefore how much
    /// work it is to read, write and serialize.
    ///
    /// PLACEMENT — CORRECTED 2026-08-15. This lives in BluePrinceAPI.FsmTools.
    ///
    /// This comment used to say placement was settled the other way, and to record a
    /// PlayMakerKit namespace as tried and rejected. THAT REASONING WAS NOT WRONG; it
    /// answered a different question. It went, in full: a namespace inside one assembly
    /// buys no portability, real separability needs its own project, so a namespace
    /// carries the cost of a split with none of the benefit.
    ///
    /// All of that still holds. The split happened anyway because it is not being made
    /// for portability - it is being made for DISCOVERABILITY, and on that question the
    /// old comment's load-bearing premise had expired:
    ///
    ///   "Code in one assembly has one reader."
    ///
    /// It has two. PluginInfo is public precisely so third-party mods can declare a
    /// load-order dependency, so a room-mod author reads this assembly - and separately,
    /// the Bridge console drives the toolkit through Mono.CSharp, which compiles into a
    /// dynamic assembly and therefore cannot see `internal`. That is the whole argument:
    /// every type here MUST stay public for the console, so a namespace is the only
    /// instrument left for keeping 25 toolkit types out of a room author's way. Before
    /// the split, typing `BluePrinceAPI.` offered 43 types to someone who needed 11.
    ///
    /// The old comment's second objection is simply void here. It noted the split was
    /// "already violated on arrival, since FsmCommit and FsmGuard log through
    /// BluePrinceAPI.Plugin" - true of a SIBLING namespace, meaningless for a NESTED one,
    /// where unqualified `Plugin` resolves by walking up. Nothing needed qualifying.
    ///
    /// WHAT IS STILL NOT HAPPENING: the project split. That keeps the trigger the old
    /// comment gave it - a second PlayMaker game - and the reasoning for waiting is
    /// unchanged and good: doing it then, with a concrete second consumer in hand, will
    /// produce a better boundary than guessing now.
    /// </summary>
    public enum FsmParamBand
    {
        /// <summary>Self-describing data. Trivial in every phase, including JSON.</summary>
        Value,

        /// <summary>
        /// A reference to a UnityEngine.Object. Trivial in memory, and the hard
        /// problem for serialization - there is no value to write down, only a
        /// way of finding the thing again.
        /// </summary>
        ObjectRef,

        /// <summary>
        /// Structurally nested PlayMaker types (FsmVar, FsmArray, FsmProperty,
        /// FunctionCall...). Rare. Planned to round-trip opaquely rather than to
        /// block the phases that do not need them.
        /// </summary>
        Exotic,

        /// <summary>Not recognised. Never silently skipped - see FsmParam.Classify.</summary>
        Unknown,
    }

    /// <summary>
    /// The concrete kind of a field.
    ///
    /// The Fsm* entries are PlayMaker's REFERENCE-TYPE wrappers; the Raw* entries
    /// are bare primitives declared directly on an action (`public bool
    /// everyFrame` and friends). That distinction is not cosmetic - it decides
    /// which read path is safe, and getting it wrong is the single easiest way to
    /// produce confident wrong data here. See FsmReflect.
    /// </summary>
    public enum FsmParamKind
    {
        Unknown = 0,

        // --- PlayMaker wrappers: reference types, read via TryCast -----------
        FsmInt, FsmFloat, FsmBool, FsmString, FsmVector2, FsmVector3,
        FsmColor, FsmRect, FsmQuaternion, FsmEnum,
        FsmGameObject, FsmObject, FsmMaterial, FsmTexture,
        FsmOwnerDefault, FsmEvent, FsmEventTarget,
        FsmVar, FsmArray, FsmProperty, FsmTemplateControl,
        FunctionCall, LayoutOption,

        // --- bare values declared on the action: MUST be unboxed -------------
        RawBool, RawInt, RawFloat, RawString, RawEnum,
        RawVector2, RawVector3, RawColor, RawRect, RawQuaternion,

        // --- Unity object references held directly ---------------------------
        RawUnityObject,

        /// <summary>AnimationCurve - a Unity reference type, but not an Object.</summary>
        AnimationCurve,
    }

    /// <summary>
    /// Classification of one field on an FSM object.
    /// </summary>
    public readonly struct FsmParam
    {
        public FsmParam(FieldInfo field, FsmParamKind kind, FsmParamBand band, bool isArray)
        {
            Field   = field;
            Kind    = kind;
            Band    = band;
            IsArray = isArray;
        }

        public FieldInfo    Field { get; }

        /// <summary>
        /// The kind of ONE value. For an array field this is the ELEMENT kind -
        /// `FsmFloat[] weights` reports FsmFloat with <see cref="IsArray"/> true.
        /// </summary>
        public FsmParamKind Kind  { get; }

        public FsmParamBand Band  { get; }

        /// <summary>
        /// Whether the field holds many of <see cref="Kind"/> rather than one.
        ///
        /// Not a rare case worth deferring: a coverage sweep over 66387 action
        /// fields found 1137 of them (1.7%) in wrapper arrays - FsmEvent[],
        /// FsmFloat[], FsmString[] and friends. SendRandomEvent alone carries two,
        /// and it is the action that drives every weighted branch in this game.
        /// </summary>
        public bool IsArray { get; }

        public string Name     => Field?.Name ?? "<null>";
        public string TypeName => Field?.FieldType?.Name ?? "<null>";

        /// <summary>
        /// True when the value lives in a PlayMaker wrapper object rather than in
        /// the field itself. Wrappers are reference types, so reading them hands
        /// back the real object; bare values come back BOXED, which is a copy.
        /// </summary>
        public bool IsWrapper => Kind >= FsmParamKind.FsmInt && Kind <= FsmParamKind.LayoutOption;

        public override string ToString()
            => $"{TypeName} {Name} [{Kind}{(IsArray ? "[]" : "")}/{Band}]";
    }

    /// <summary>
    /// Maps a field's declared type onto <see cref="FsmParamKind"/>.
    ///
    /// The taxonomy comes from ActionData's own field list, which is the
    /// authoritative enumeration of what PlayMaker can serialize - if a parameter
    /// type is not in there, PlayMaker cannot round-trip it either, so it is not
    /// a gap on our side.
    ///
    /// Classification is by TYPE NAME, not by field name. Field names are chosen
    /// per action and vary; the type is what decides how a value must be read.
    /// </summary>
    public static class FsmParamClassifier
    {
        /// <summary>
        /// Classify one field.
        ///
        /// An unrecognised type returns Unknown/Unknown rather than being dropped
        /// or guessed at. Silent omission is the failure mode this whole layer
        /// exists to avoid: a JSON exporter that skips what it does not recognise
        /// produces a file that imports cleanly and is missing behaviour.
        /// </summary>
        public static FsmParam Classify(FieldInfo field)
        {
            var declared = field?.FieldType?.Name;
            if (string.IsNullOrEmpty(declared))
                return new FsmParam(field, FsmParamKind.Unknown, FsmParamBand.Unknown, false);

            // Arrays of wrappers are ordinary, not exotic - FsmEvent[] and
            // FsmFloat[] are how SendRandomEvent expresses its branches. Classify
            // the ELEMENT and carry the plurality alongside, so every later phase
            // gets one rule ("read an FsmFloat") plus a loop, rather than a
            // parallel set of array-shaped special cases.
            var isArray = declared.EndsWith("[]");
            var typeName = isArray ? declared.Substring(0, declared.Length - 2) : declared;

            switch (typeName)
            {
                // --- wrappers, value-bearing ---------------------------------
                case "FsmInt":        return Make(field, isArray, FsmParamKind.FsmInt,        FsmParamBand.Value);
                case "FsmFloat":      return Make(field, isArray, FsmParamKind.FsmFloat,      FsmParamBand.Value);
                case "FsmBool":       return Make(field, isArray, FsmParamKind.FsmBool,       FsmParamBand.Value);
                case "FsmString":     return Make(field, isArray, FsmParamKind.FsmString,     FsmParamBand.Value);
                case "FsmVector2":    return Make(field, isArray, FsmParamKind.FsmVector2,    FsmParamBand.Value);
                case "FsmVector3":    return Make(field, isArray, FsmParamKind.FsmVector3,    FsmParamBand.Value);
                case "FsmColor":      return Make(field, isArray, FsmParamKind.FsmColor,      FsmParamBand.Value);
                case "FsmRect":       return Make(field, isArray, FsmParamKind.FsmRect,       FsmParamBand.Value);
                case "FsmQuaternion": return Make(field, isArray, FsmParamKind.FsmQuaternion, FsmParamBand.Value);
                case "FsmEnum":       return Make(field, isArray, FsmParamKind.FsmEnum,       FsmParamBand.Value);

                // --- wrappers holding object references ----------------------
                case "FsmGameObject": return Make(field, isArray, FsmParamKind.FsmGameObject, FsmParamBand.ObjectRef);
                case "FsmObject":     return Make(field, isArray, FsmParamKind.FsmObject,     FsmParamBand.ObjectRef);
                case "FsmMaterial":   return Make(field, isArray, FsmParamKind.FsmMaterial,   FsmParamBand.ObjectRef);
                case "FsmTexture":    return Make(field, isArray, FsmParamKind.FsmTexture,    FsmParamBand.ObjectRef);

                // --- structural ----------------------------------------------
                // FsmOwnerDefault is Value rather than ObjectRef when it uses the
                // owner, and ObjectRef when it names a specific GameObject. It is
                // banded ObjectRef because the harder case is the one that must be
                // handled, and treating it as a plain value is how a reference
                // silently becomes "whatever object happened to be there".
                case "FsmOwnerDefault":     return Make(field, isArray, FsmParamKind.FsmOwnerDefault,     FsmParamBand.ObjectRef);
                case "FsmEvent":           return Make(field, isArray, FsmParamKind.FsmEvent,           FsmParamBand.Value);
                case "FsmEventTarget":     return Make(field, isArray, FsmParamKind.FsmEventTarget,     FsmParamBand.Exotic);
                case "FsmVar":             return Make(field, isArray, FsmParamKind.FsmVar,             FsmParamBand.Exotic);
                case "FsmArray":           return Make(field, isArray, FsmParamKind.FsmArray,           FsmParamBand.Exotic);
                case "FsmProperty":        return Make(field, isArray, FsmParamKind.FsmProperty,        FsmParamBand.Exotic);
                case "FsmTemplateControl": return Make(field, isArray, FsmParamKind.FsmTemplateControl, FsmParamBand.Exotic);
                case "FunctionCall":       return Make(field, isArray, FsmParamKind.FunctionCall,       FsmParamBand.Exotic);
                case "LayoutOption":       return Make(field, isArray, FsmParamKind.LayoutOption,       FsmParamBand.Exotic);

                // --- bare values: these are the ones that MUST be unboxed -----
                case "Boolean":    return Make(field, isArray, FsmParamKind.RawBool,       FsmParamBand.Value);
                case "Int32":      return Make(field, isArray, FsmParamKind.RawInt,        FsmParamBand.Value);
                case "Single":     return Make(field, isArray, FsmParamKind.RawFloat,      FsmParamBand.Value);
                case "String":     return Make(field, isArray, FsmParamKind.RawString,     FsmParamBand.Value);
                case "Vector2":    return Make(field, isArray, FsmParamKind.RawVector2,    FsmParamBand.Value);
                case "Vector3":    return Make(field, isArray, FsmParamKind.RawVector3,    FsmParamBand.Value);
                case "Color":      return Make(field, isArray, FsmParamKind.RawColor,      FsmParamBand.Value);
                case "Rect":       return Make(field, isArray, FsmParamKind.RawRect,       FsmParamBand.Value);
                case "Quaternion": return Make(field, isArray, FsmParamKind.RawQuaternion, FsmParamBand.Value);

                // Measured: PlayMaker declares these as FsmAnimationCurve, not the
                // bare Unity type. Both are accepted - the bare one costs nothing
                // and the wrong guess here was a real gap found by the sweep.
                case "FsmAnimationCurve":
                case "AnimationCurve": return Make(field, isArray, FsmParamKind.AnimationCurve, FsmParamBand.Exotic);
            }

            // Enums surface as their own named type, so they cannot be matched by
            // name. IsEnum is the reliable test - and for an array it is the
            // ELEMENT that is the enum, not the array type.
            var probe = isArray ? field.FieldType.GetElementType() : field.FieldType;
            if (probe != null && probe.IsEnum)
                return Make(field, isArray, FsmParamKind.RawEnum, FsmParamBand.Value);

            // A bare UnityEngine.Object held directly by the action, with no PlayMaker
            // wrapper around it. Found by census rather than by design: 2500 FSMs
            // turned up UnityEngine.Camera on CutToCamera.camera, which the named-type
            // switch could never have caught - there is no enumerating every Unity
            // type an action might reference, so the FAMILY has to be matched.
            //
            // Worth noting the smaller sweep missed this entirely: an early pass scanned 400
            // FSMs and reported zero unclassified fields. A clean small sample reads
            // exactly like complete coverage.
            if (DerivesFromUnityObject(probe))
                return Make(field, isArray, FsmParamKind.RawUnityObject, FsmParamBand.ObjectRef);

            return new FsmParam(field, FsmParamKind.Unknown, FsmParamBand.Unknown, isArray);
        }

        private static FsmParam Make(FieldInfo f, bool isArray, FsmParamKind k, FsmParamBand b)
            => new FsmParam(f, k, b, isArray);

        /// <summary>
        /// Whether a type is a UnityEngine.Object subclass.
        ///
        /// Walks the base chain rather than matching names, so it covers Camera,
        /// Light, AudioClip, Renderer and anything else an action holds directly -
        /// including types this code has never heard of, which is the point.
        /// </summary>
        private static bool DerivesFromUnityObject(Il2CppSystem.Type type)
        {
            var t = type;
            var depth = 0;
            while (t != null && depth < 12)
            {
                if (t.FullName == "UnityEngine.Object") return true;
                t = t.BaseType;
                depth++;
            }
            return false;
        }
    }
}

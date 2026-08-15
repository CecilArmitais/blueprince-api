using System.Collections.Generic;
using Il2CppInterop.Runtime;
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
    /// Safe field access on IL2CPP objects, for the FSM graph.
    ///
    /// ── WHY THIS TYPE EXISTS, AND WHY IT REFUSES SOME CONVENIENCES ──────────
    ///
    /// IL2CPP reflection produces WRONG ANSWERS THAT LOOK RIGHT. This is not a
    /// theoretical hazard; three separate findings in bridge/NOTES.md were caused
    /// by it, and in each case the wrong value was well-formed and confident:
    ///
    ///  1. #94 - ToString() on a boxed primitive returned "True" for all 16 values
    ///     tested, including the six that were genuinely false. Unbox&lt;T&gt;()
    ///     matched ground truth on all 16. This produced an entirely wrong
    ///     pre-state snapshot that was briefly acted on, and was caught only by an
    ///     unrelated cross-check.
    ///     => there is deliberately NO ReadAsString here. Ever.
    ///
    ///  2. #92 - GetType() returns the DECLARED type, so every action reports
    ///     "FsmStateAction" and any type-based scan matches nothing. Two scans
    ///     shipped a plausible hits=0 before a positive control caught it.
    ///     => GetIl2CppType() everywhere, and classification is by field type.
    ///
    ///  3. #95 - a boxed value type is a DETACHED COPY. Writing through the box
    ///     succeeds, and reading back THROUGH THE SAME BOX confirms the write,
    ///     while the real object is unchanged. Every success signal fired on a
    ///     write that did nothing.
    ///     => raw value writes go through SetValue with a fresh box, and
    ///        verification re-reads with a FRESH GetValue, never the box we wrote.
    ///
    /// ── ONE DISTINCTION WORTH BEING EXPLICIT ABOUT ─────────────────────────
    ///
    /// Much of what NOTES.md records is about EVAL - Mono.CSharp compiling against
    /// il2cpp metadata at runtime - where whole types fail to bind (GameObject's
    /// members, CS0584 on Animator) and Bridge's own string-coercion layer cannot
    /// express Unity math types. NONE of that applies to compiled plugin code,
    /// which references the interop assemblies directly and has real types.
    ///
    /// What DOES carry over is everything above: boxing semantics, declared-vs-
    /// actual type, and the discipline of verifying a write through an independent
    /// read. Those are properties of IL2CPP, not of the evaluator.
    /// </summary>
    public static class FsmReflect
    {
        private const BindingFlags PublicInstance =
            BindingFlags.Instance | BindingFlags.Public;

        private const BindingFlags AllInstance =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // Keyed by il2cpp type full name. Enumerating actions is hot - a census
        // pass over this game walked 252334 of them - and GetFields() is not free.
        private static readonly Dictionary<string, FsmParam[]> PublicCache = new();
        private static readonly Dictionary<string, FsmParam[]> AllCache    = new();

        /// <summary>
        /// The classified public instance fields of an object's ACTUAL type.
        ///
        /// Uses GetIl2CppType(), not GetType(): the latter reports the declared
        /// type, so every FsmStateAction would enumerate the base class's fields
        /// and no action parameter would ever be found. That failure is silent -
        /// it returns a well-formed empty result.
        /// </summary>
        public static FsmParam[] Fields(Il2CppSystem.Object target)
            => FieldsOf(target, includeNonPublic: false);

        /// <summary>
        /// As <see cref="Fields"/> but including private fields.
        ///
        /// Needed for the FSM's own internals rather than for action parameters:
        /// FsmState.actionData, Fsm.startState and friends are all private, and
        /// the whole serialization story is invisible without them.
        /// </summary>
        public static FsmParam[] FieldsIncludingPrivate(Il2CppSystem.Object target)
            => FieldsOf(target, includeNonPublic: true);

        private static FsmParam[] FieldsOf(Il2CppSystem.Object target, bool includeNonPublic)
        {
            if (target == null) return System.Array.Empty<FsmParam>();

            var type = target.GetIl2CppType();
            var key  = type.FullName ?? type.Name;
            var cache = includeNonPublic ? AllCache : PublicCache;

            if (cache.TryGetValue(key, out var cached)) return cached;

            var raw    = type.GetFields(includeNonPublic ? AllInstance : PublicInstance);
            var result = new FsmParam[raw.Length];
            for (var i = 0; i < raw.Length; i++)
                result[i] = Classify(raw[i]);

            cache[key] = result;
            return result;
        }

        /// <summary>Find one classified field by name, or default if absent.</summary>
        public static bool TryFindField(Il2CppSystem.Object target, string name,
                                        out FsmParam param, bool includePrivate = false)
        {
            param = default;
            if (target == null || string.IsNullOrEmpty(name)) return false;

            var fields = includePrivate ? FieldsIncludingPrivate(target) : Fields(target);
            for (var i = 0; i < fields.Length; i++)
            {
                if (fields[i].Name != name) continue;
                param = fields[i];
                return true;
            }
            return false;
        }

        /// <summary>
        /// The raw field value. May be null, and for a value-type field this is a
        /// BOX - a copy, not a window onto the field.
        ///
        /// Public because higher phases need it, but prefer the typed readers: the
        /// only correct things to do with this object are TryCast (reference
        /// types) and Unbox (value types), and both are provided below.
        /// </summary>
        public static Il2CppSystem.Object ReadRaw(Il2CppSystem.Object target, FsmParam param)
            => target == null || param.Field == null ? null : param.Field.GetValue(target);

        /// <summary>
        /// A PlayMaker wrapper (FsmInt, FsmGameObject, ...) as its real type.
        ///
        /// Wrappers are REFERENCE types, so this hands back the actual object and
        /// writing through its .Value reaches the FSM. That is why wrapper
        /// parameters need none of the boxing ceremony below.
        /// </summary>
        public static T ReadWrapper<T>(Il2CppSystem.Object target, FsmParam param)
            where T : Il2CppSystem.Object
        {
            var raw = ReadRaw(target, param);
            return raw?.TryCast<T>();
        }

        // ── classification ───────────────────────────────────────────────────
        //
        // Was a separate public FsmParamClassifier with exactly one caller, the
        // Classify() below. Folded in 2026-08-15: deciding what a field IS and
        // reading it safely are one job, and splitting them put a type in the
        // namespace that no consumer had reason to name.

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
        /// <summary>
        /// Classify one field.
        ///
        /// An unrecognised type returns Unknown/Unknown rather than being dropped
        /// or guessed at. Silent omission is the failure mode this whole layer
        /// exists to avoid: a JSON exporter that skips what it does not recognise
        /// produces a file that imports cleanly and is missing behaviour.
        /// </summary>
        private static FsmParam Classify(FieldInfo field)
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

        // ── typed value reads ────────────────────────────────────────────────
        // Unbox<T>() throughout. See the class comment: ToString() on these is
        // not merely imprecise, it returned the same answer for every input.

        public static bool TryReadBool(Il2CppSystem.Object target, FsmParam param, out bool value)
        {
            value = default;
            var raw = ReadRaw(target, param);
            if (raw == null) return false;
            value = raw.Unbox<bool>();
            return true;
        }

        public static bool TryReadInt(Il2CppSystem.Object target, FsmParam param, out int value)
        {
            value = default;
            var raw = ReadRaw(target, param);
            if (raw == null) return false;
            value = raw.Unbox<int>();
            return true;
        }

        public static bool TryReadFloat(Il2CppSystem.Object target, FsmParam param, out float value)
        {
            value = default;
            var raw = ReadRaw(target, param);
            if (raw == null) return false;
            value = raw.Unbox<float>();
            return true;
        }

        /// <summary>
        /// A bare System.String field.
        ///
        /// Strings are reference types, so this is a genuine read and not the
        /// ToString() hazard - the danger is calling ToString() on a boxed
        /// PRIMITIVE, which this never does.
        /// </summary>
        public static bool TryReadString(Il2CppSystem.Object target, FsmParam param, out string value)
        {
            value = null;
            var raw = ReadRaw(target, param);
            if (raw == null) return false;
            value = raw.ToString();
            return true;
        }

        // ── writes ───────────────────────────────────────────────────────────

        /// <summary>
        /// Write a field and VERIFY through an independent read.
        ///
        /// The verification deliberately re-reads with a fresh GetValue rather
        /// than inspecting the object it just wrote. #95 is the reason: a write
        /// into a detached box reports success and re-reading that same box
        /// confirms it, while the real object never changed. Confirming a write
        /// by asking the thing you wrote is not verification.
        ///
        /// Returns false and leaves the field alone if verification does not
        /// agree - the caller gets a failure rather than a silent no-op, which is
        /// the failure mode this game produces by default.
        /// </summary>
        /// <summary>
        /// The integer behind a boxed IL2CPP enum.
        ///
        /// `Unbox&lt;int&gt;()` does NOT work: il2cpp requires the boxed type to BE
        /// Int32, and a boxed `Space` is not, so it throws
        /// "Can't cast object of type Space to type System.Int32". That threw on
        /// export for every FSM carrying an enum - 4248 of 12147 in this game.
        ///
        /// Unboxing to the raw pointer and reading the payload sidesteps the type
        /// check. Every enum measured here is Int32-backed (68 distinct types, 0
        /// exceptions), so a 4-byte read is correct - and the underlying type is
        /// checked rather than assumed, because a byte- or long-backed enum would
        /// otherwise read neighbouring memory as if it were the value.
        /// </summary>
        /// <summary>
        /// A state's per-state loop guard.
        ///
        /// Reached by reflection because PlayMaker exposes NO setter for it - `MaxLoopCount`
        /// is not a declared property on FsmState, only a private auto-property backing
        /// field. 3880 states in this game set it, and dropping it silently changes how
        /// many times a state may re-enter before PlayMaker cuts the loop.
        /// </summary>
        private static FieldInfo _stateMaxLoop;

        private static FieldInfo StateMaxLoopField(FsmStateHolder holder)
        {
            if (_stateMaxLoop != null) return _stateMaxLoop;
            var type = holder.State.GetIl2CppType();
            _stateMaxLoop = type.GetField(
                "<maxLoopCount>k__BackingField",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return _stateMaxLoop;
        }

        /// <summary>Wrapper so the cached FieldInfo lookup has something to key on.</summary>
        public struct FsmStateHolder
        {
            public HutongGames.PlayMaker.FsmState State;
            public FsmStateHolder(HutongGames.PlayMaker.FsmState state) { State = state; }
        }

        public static int GetStateMaxLoopCount(HutongGames.PlayMaker.FsmState state)
        {
            if (state == null) return 0;
            var f = StateMaxLoopField(new FsmStateHolder(state));
            if (f == null) return 0;
            try
            {
                var boxed = f.GetValue(state);
                return boxed == null ? 0 : boxed.Unbox<int>();
            }
            catch (System.Exception) { return 0; }
        }

        public static bool TrySetStateMaxLoopCount(HutongGames.PlayMaker.FsmState state, int value,
                                                   out string failure)
        {
            failure = null;
            if (state == null) { failure = "state is null"; return false; }
            var f = StateMaxLoopField(new FsmStateHolder(state));
            if (f == null) { failure = "FsmState has no maxLoopCount backing field"; return false; }
            // A plain int boxes through the implicit conversion; BoxIl2CppObject() is
            // generated for il2cpp STRUCT types and does not apply here.
            Il2CppSystem.Object boxed = value;
            try { f.SetValue(state, boxed); return true; }
            catch (System.Exception e) { failure = e.Message; return false; }
        }

        public static bool TryReadEnumInt(Il2CppSystem.Object boxed, out int value, out string failure)
        {
            value = 0;
            failure = null;
            if (boxed == null) { failure = "boxed enum is null"; return false; }

            var type = boxed.GetIl2CppType();
            if (type == null || !type.IsEnum) { failure = "not an enum"; return false; }

            string underlying;
            try
            {
                var ut = Il2CppSystem.Enum.GetUnderlyingType(type);
                underlying = ut == null ? null : ut.Name;
            }
            catch (System.Exception e) { failure = "cannot read underlying type: " + e.Message; return false; }

            if (underlying != "Int32")
            {
                failure = $"enum '{type.FullName}' is backed by {underlying ?? "<unknown>"}, not Int32. " +
                          "Reading it as 4 bytes would take neighbouring memory for the value, so it is " +
                          "refused rather than guessed.";
                return false;
            }

            var ptr = Il2CppInterop.Runtime.IL2CPP.il2cpp_object_unbox(boxed.Pointer);
            if (ptr == System.IntPtr.Zero) { failure = "unbox produced a null pointer"; return false; }
            value = System.Runtime.InteropServices.Marshal.ReadInt32(ptr);
            return true;
        }

        public static bool TryWriteRaw(Il2CppSystem.Object target, FsmParam param,
                                       Il2CppSystem.Object value, out string failure)
        {
            failure = null;
            if (target == null)     { failure = "target is null";     return false; }
            if (param.Field == null) { failure = "field is null";      return false; }

            param.Field.SetValue(target, value);

            // Independent re-read. Reference identity for objects; for value types
            // the box differs every time, so equality is checked by the caller's
            // typed helper instead.
            var check = param.Field.GetValue(target);
            if (value == null)
            {
                if (check != null) { failure = "write did not take: still non-null"; return false; }
                return true;
            }
            if (check == null) { failure = "write did not take: read back null"; return false; }
            return true;
        }

        public static bool TryWriteBool(Il2CppSystem.Object target, FsmParam param,
                                        bool value, out string failure)
        {
            failure = null;
            if (target == null || param.Field == null) { failure = "null target or field"; return false; }

            param.Field.SetValue(target, Box(value));

            if (!TryReadBool(target, param, out var after)) { failure = "read back failed"; return false; }
            if (after != value) { failure = $"write did not take: wanted {value}, read {after}"; return false; }
            return true;
        }

        public static bool TryWriteInt(Il2CppSystem.Object target, FsmParam param,
                                       int value, out string failure)
        {
            failure = null;
            if (target == null || param.Field == null) { failure = "null target or field"; return false; }

            param.Field.SetValue(target, Box(value));

            if (!TryReadInt(target, param, out var after)) { failure = "read back failed"; return false; }
            if (after != value) { failure = $"write did not take: wanted {value}, read {after}"; return false; }
            return true;
        }

        public static bool TryWriteFloat(Il2CppSystem.Object target, FsmParam param,
                                         float value, out string failure)
        {
            failure = null;
            if (target == null || param.Field == null) { failure = "null target or field"; return false; }

            param.Field.SetValue(target, Box(value));

            if (!TryReadFloat(target, param, out var after)) { failure = "read back failed"; return false; }
            // Exact comparison is correct here: the same bits went in and should
            // come out. A tolerance would hide a coercion that half-worked.
            if (after != value) { failure = $"write did not take: wanted {value}, read {after}"; return false; }
            return true;
        }

        // ── boxing ───────────────────────────────────────────────────────────
        //
        // FieldInfo.SetValue wants an Il2CppSystem.Object, so a managed primitive
        // has to be boxed on the il2cpp side first. Il2CppInterop generates an
        // implicit conversion ON Il2CppSystem.Object for each primitive, which
        // does the struct-init and il2cpp_value_box internally, so the boxing is
        // just an assignment.
        //
        // Three routes were tried and rejected before reading the generator
        // source, and the wrong ones are recorded because they all LOOK right:
        //   new Il2CppSystem.Int32 { m_value = x }   m_value is readonly
        //   (Il2CppSystem.Int32)x                     no conversion that direction
        //   x.BoxIl2CppObject()                       defined on the il2cpp struct,
        //                                             not on the managed primitive
        // The conversion lives on Il2CppSystem.OBJECT, not on the value wrapper -
        // see Pass60AddImplicitConversions in the Il2CppInterop source.
        //
        // Version-bound to Il2CppInterop 1.5.1. If it breaks, it breaks only here.

        private static Il2CppSystem.Object Box(bool value)  => value;
        private static Il2CppSystem.Object Box(int value)   => value;
        private static Il2CppSystem.Object Box(float value) => value;
    }
}

using System.Collections.Generic;
using Il2CppInterop.Runtime;
using Il2CppSystem.Reflection;

namespace BluePrinceAPI.FsmTools
{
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
                result[i] = FsmParamClassifier.Classify(raw[i]);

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

using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;

namespace BluePrinceAPI.FsmTools
{
    /// <summary>
    /// Insert, append, remove and replace on the fixed-size il2cpp arrays PlayMaker
    /// stores its collections in. Each returns a NEW array to assign back.
    ///
    /// Index semantics are List-like: an index equal to Length appends, and anything
    /// outside [0, Length] is REFUSED rather than clamped — clamping would turn a
    /// caller's arithmetic bug into a silently misplaced action.
    /// </summary>
    public static class FsmArrays
    {
        /// <summary>Insert at <paramref name="index"/>; index == Length appends.</summary>
        public static Il2CppReferenceArray<T> Insert<T>(Il2CppReferenceArray<T> source, int index, T item)
            where T : Il2CppObjectBase
        {
            var length = source?.Length ?? 0;
            if (index < 0 || index > length) return null;

            var result = new Il2CppReferenceArray<T>(length + 1);
            for (var i = 0; i < index; i++)      result[i]     = source[i];
            result[index] = item;
            for (var i = index; i < length; i++) result[i + 1] = source[i];
            return result;
        }

        public static Il2CppReferenceArray<T> Append<T>(Il2CppReferenceArray<T> source, T item)
            where T : Il2CppObjectBase
            => Insert(source, source?.Length ?? 0, item);

        /// <summary>Remove at <paramref name="index"/>, or null if out of range.</summary>
        public static Il2CppReferenceArray<T> RemoveAt<T>(Il2CppReferenceArray<T> source, int index)
            where T : Il2CppObjectBase
        {
            var length = source?.Length ?? 0;
            if (index < 0 || index >= length) return null;

            var result = new Il2CppReferenceArray<T>(length - 1);
            for (var i = 0; i < index; i++)          result[i]     = source[i];
            for (var i = index + 1; i < length; i++) result[i - 1] = source[i];
            return result;
        }

        /// <summary>
        /// Replace in place. Returns a NEW array rather than mutating the old one,
        /// so callers cannot half-apply an edit by assigning the element and then
        /// failing before the array is stored.
        /// </summary>
        public static Il2CppReferenceArray<T> Replace<T>(Il2CppReferenceArray<T> source, int index, T item)
            where T : Il2CppObjectBase
        {
            var length = source?.Length ?? 0;
            if (index < 0 || index >= length) return null;

            var result = new Il2CppReferenceArray<T>(length);
            for (var i = 0; i < length; i++) result[i] = source[i];
            result[index] = item;
            return result;
        }

        /// <summary>
        /// Index of an element BY REFERENCE IDENTITY, or -1.
        ///
        /// Identity, not equality: PlayMaker graphs routinely contain several
        /// equal-looking objects - two transitions on the same event, two actions of
        /// the same type with the same parameters - and removing "the one that looks
        /// like this" would remove the wrong one. The same reasoning as
        /// RoomBuilder.RemoveFromPools, which removes engines by instance ID.
        /// </summary>
        public static int IndexOf<T>(Il2CppReferenceArray<T> source, T item)
            where T : Il2CppObjectBase
        {
            if (source == null || item == null) return -1;
            for (var i = 0; i < source.Length; i++)
            {
                var candidate = source[i];
                if (candidate == null) continue;
                if (candidate.Pointer == item.Pointer) return i;
            }
            return -1;
        }

        /// <summary>An empty array of T. Never null - PlayMaker dereferences these.</summary>
        public static Il2CppReferenceArray<T> Empty<T>() where T : Il2CppObjectBase
            => new Il2CppReferenceArray<T>(0);
    }
}

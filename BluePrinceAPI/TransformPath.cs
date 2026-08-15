using System.Collections.Generic;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// A transform's position in its hierarchy, as a "/"-joined string.
    ///
    /// One implementation, because there were three: FsmTools.FsmRef.AbsolutePath,
    /// RoomFsmInstaller.PathOf and RoomDiagnostics.PathOf, each private, each written
    /// for its own caller, and each with a different depth guard - 32, 16 and 12. None
    /// of those numbers was justified where it sat; they are now one number.
    ///
    /// THE GUARD IS AGAINST A CYCLE, NOT AGAINST DEPTH. A transform hierarchy cannot
    /// legally contain one, so the guard should never bind on real data - it exists so
    /// that a corrupt graph produces a long string instead of hanging the editor or the
    /// frame loop. A more generous limit therefore costs nothing but characters, which
    /// is why the widest of the three won rather than the narrowest.
    ///
    /// <see cref="Absolute"/>'s output is COMPARED, not just displayed - FsmTools.FsmRef
    /// matches it against an encoded `asset:` path - so its format is load-bearing and
    /// must not be "tidied". <see cref="RelativeTo"/> is for diagnostics only.
    /// </summary>
    internal static class TransformPath
    {
        private const int MaxDepth = 32;

        /// <summary>
        /// Every ancestor name from the scene root down, joined by "/".
        ///
        /// This is the form <see cref="FsmTools.FsmRef"/> encodes and resolves against,
        /// so a change here silently breaks every `asset:` reference in every shipped
        /// document. It is not a display helper.
        /// </summary>
        internal static string Absolute(Transform target)
        {
            if (target == null) return "<null>";

            var parts = new List<string>();
            var node = target;
            var depth = 0;
            while (node != null && depth < MaxDepth)
            {
                parts.Add(node.name);
                node = node.parent;
                depth++;
            }
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        /// <summary>
        /// The path from <paramref name="root"/> down to <paramref name="target"/>,
        /// excluding the root's own name. "." when they are the same object.
        ///
        /// A null root means there is nothing to be relative to, so this falls back to
        /// <see cref="Absolute"/> rather than returning a bare leaf name - a leaf name
        /// in an error message reads as a path and is one of the easier ways to send
        /// someone looking in the wrong place.
        /// </summary>
        internal static string RelativeTo(Transform target, Transform root)
        {
            if (target == null) return "<null>";
            if (root == null) return Absolute(target);
            if (target == root) return ".";

            var path = target.name;
            var p = target.parent;
            var guard = 0;
            while (p != null && p != root && guard < MaxDepth)
            {
                path = p.name + "/" + path;
                p = p.parent;
                guard++;
            }
            return path;
        }
    }
}

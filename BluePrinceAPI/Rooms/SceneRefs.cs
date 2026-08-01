using System.Collections.Generic;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// The live scene objects the room pipeline needs, resolved fresh each
    /// scene load.
    ///
    /// None of these survive a day transition: everything under __SYSTEM is
    /// destroyed and rebuilt, taking The Room Engines, Draft Code and the
    /// RoomDatabase with it. Never cache an instance of this across scenes.
    /// </summary>
    internal sealed class SceneRefs
    {
        public RoomDraftHelper Helper;
        public RoomDatabase    Database;
        public GameObject      RoomSources;   // "The Room Engines"

        /// <summary>
        /// Resolve everything from a single RoomDraftHelper lookup.
        ///
        /// Entering through the helper rather than by object path is deliberate:
        /// it hands us both the database and the engines parent, and it does not
        /// depend on __SYSTEM's hierarchy layout staying put.
        /// </summary>
        public static bool TryResolve(out SceneRefs refs, out string reason)
        {
            refs = null;

            var helper = FindFirst<RoomDraftHelper>();
            if (helper == null)
            {
                reason = "no RoomDraftHelper in the scene (not a gameplay scene, or __SYSTEM not built yet)";
                return false;
            }

            var db = helper.Database;
            if (db == null)
            {
                reason = "RoomDraftHelper found but its Database is null";
                return false;
            }

            var sources = helper.RoomSources;
            if (sources == null)
            {
                reason = "RoomDraftHelper found but its RoomSources ('The Room Engines') is null";
                return false;
            }

            refs = new SceneRefs { Helper = helper, Database = db, RoomSources = sources };
            reason = null;
            return true;
        }

        /// <summary>
        /// First live scene instance of a component type, including inactive
        /// ones. Resources.FindObjectsOfTypeAll also returns prefab assets, so
        /// the scene check is what keeps this to "what is actually running".
        /// </summary>
        private static T FindFirst<T>() where T : Component
        {
            var all = Resources.FindObjectsOfTypeAll<T>();
            if (all == null) return null;

            for (var i = 0; i < all.Length; i++)
            {
                var c = all[i];
                if (c == null) continue;
                if (!c.gameObject.scene.IsValid()) continue;   // asset, not a scene object
                return c;
            }
            return null;
        }

        /// <summary>
        /// Find a live scene GameObject by exact name, inactive included.
        ///
        /// GameObject.Find is tried first because it is cheap, but it only sees
        /// active objects; the fallback scan is what makes this reliable for
        /// rotators and pools that may be parked inactive.
        /// </summary>
        public static GameObject FindSceneObject(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;

            var quick = GameObject.Find(name);
            if (quick != null) return quick;

            var all = Resources.FindObjectsOfTypeAll<Transform>();
            if (all == null) return null;

            for (var i = 0; i < all.Length; i++)
            {
                var t = all[i];
                if (t == null) continue;
                if (t.name != name) continue;
                var go = t.gameObject;
                if (!go.scene.IsValid()) continue;
                return go;
            }
            return null;
        }

        /// <summary>
        /// How many live scene objects carry this name.
        ///
        /// This backs the name-collision gate. PlayMaker resolves objects by
        /// name and returns an arbitrary first match, so introducing a duplicate
        /// name gives draft logic a coin-flip chance of grabbing the wrong one —
        /// a silent wrong-branch stall with no log output that cost a full
        /// debugging cycle once already.
        ///
        /// Answered from <see cref="SceneNameCensus"/> rather than by walking the
        /// scene per call. The walk is 218 ms against 143k transforms and this
        /// used to run twice per validation, which was the entire ~10 s validation
        /// cost at launch. Same snapshot semantics, one walk per scene.
        /// </summary>
        public static int CountSceneObjectsNamed(string name)
        {
            return SceneNameCensus.CountNamed(name);
        }

        /// <summary>
        /// Every picker list carrying this name.
        ///
        /// Deliberately returns all matches rather than one. The baseline lists
        /// under Room Lists &gt; UntouchedPickers and the live working copies
        /// under THE DRAFT &gt; PLAN PICKER share names, and a room needs to be
        /// in both, so matching by name joins both in one pass.
        /// </summary>
        public static List<PlayMakerArrayListProxy> FindPools(string poolName)
        {
            var found = new List<PlayMakerArrayListProxy>();
            if (string.IsNullOrEmpty(poolName)) return found;

            var all = Resources.FindObjectsOfTypeAll<PlayMakerArrayListProxy>();
            if (all == null) return found;

            for (var i = 0; i < all.Length; i++)
            {
                var p = all[i];
                if (p == null) continue;
                if (p.name != poolName) continue;
                if (!p.gameObject.scene.IsValid()) continue;
                found.Add(p);
            }
            return found;
        }
    }
}

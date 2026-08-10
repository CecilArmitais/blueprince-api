using System.Collections.Generic;
using HutongGames.PlayMaker;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// Builds the four layers a draftable room needs: the prefab, the engine,
    /// the RoomDatabase record and pool membership.
    ///
    /// Every constant here was measured against the live game, and most of them
    /// replaced a guess that failed in a specific, observed way. Where that is
    /// so, the failure is named at the point it matters — those comments are the
    /// reason the numbers are not to be "tidied up".
    /// </summary>
    internal static class RoomBuilder
    {
        // No door geometry constants here any more. The measured inset - stock rooms
        // cluster at ~4.3, spread 4.0-4.9 - is recorded on DoorDefinition.Inset, which
        // is where an author meets it. Nothing in this class builds a door.

        private static GameObject _holder;

        /// <summary>
        /// A single inactive holder that every custom prefab lives under.
        ///
        /// THIS IS LOAD-BEARING. Instantiate copies activeSelf, NOT
        /// activeInHierarchy. Stock templates are assets — in no scene — so they
        /// carry activeSelf=true and still never run, and their clones are born
        /// active. A runtime prefab left inactive hands every clone
        /// activeSelf=false: the first draft of a day survives (something on the
        /// entry path activates the room you walk into) and the SECOND silently
        /// loads nothing. Two rooms were written off as game bugs on that
        /// evidence before a stock-room control settled it.
        ///
        /// Parenting under an inactive holder gives both properties at once:
        /// activeSelf=true so clones spawn active, activeInHierarchy=false so
        /// nothing on the prefab ever runs.
        ///
        /// It also fixes DontDestroyOnLoad, which applies only to ROOTS — the
        /// holder is the root, so every prefab under it survives day transitions
        /// without each needing to be a root itself.
        /// </summary>
        internal static Transform Holder
        {
            get
            {
                if (_holder != null) return _holder.transform;

                _holder = new GameObject("BluePrinceAPI Room Templates");
                SceneNameCensus.Note("BluePrinceAPI Room Templates");
                _holder.SetActive(false);
                Object.DontDestroyOnLoad(_holder);
                Plugin.Logger?.LogInfo("created inactive template holder (survives day transitions).");
                return _holder.transform;
            }
        }

        /// <summary>
        /// The room's 3D presence: the AUTHORED PREFAB, used as the room root.
        ///
        /// It used to be a new empty GameObject with the bundled prefab instantiated
        /// INSIDE it as a child named "Shell", plus `_GAMEPLAY/_DOORS` and
        /// `_GAMEPLAY/DeadEnds` assembled here in C#. All of that is gone. Doors and
        /// dead-end markers are authored content now, shipped in the prefab like the
        /// floor and the walls, and their FSMs arrive as documents through
        /// RoomFsmInstaller - the same path any other authored FSM takes.
        ///
        /// Stock rooms have no shell: the room root IS the content root, carrying its
        /// containers directly. This matches that, and it means an author sees the same
        /// hierarchy in the editor that the game gets.
        ///
        /// Instantiated INTO the inactive holder rather than created-then-parked, which
        /// gives the same guarantee more cheaply: nothing on the prefab can Awake during
        /// construction, while activeSelf stays true so clones spawn active.
        ///
        /// Returns null when the prefab is missing - the caller must not register a room
        /// with no geometry.
        /// </summary>
        public static GameObject CreatePrefab(RoomDefinition def)
        {
            var log = Plugin.Logger;

            var authored = BundleLoader.FindPrefab(def.Shell, def.SourceBundle);
            if (authored == null)
            {
                // An ERROR, and fatal. The prefab carries the floor and its colliders,
                // so a room without it is not "plain" - it is a hole the player falls
                // through. The one time this fired for real the cause was an asset NAME
                // COLLISION inside the bundle: the prefab and the manifest TextAsset were
                // both named after the room id, the loader kept the first, and FindPrefab
                // returned a TextAsset. Look for the duplicate-name warning at bundle load.
                log?.LogError(
                    $"room '{def.Id}': prefab '{def.Shell}' is not available (bundle " +
                    "missing, still loading, name wrong, or shadowed by a same-named " +
                    "asset - check for a duplicate-name warning at bundle load). The room " +
                    "cannot be built.");
                return null;
            }

            var go = Object.Instantiate(authored, Holder, false);
            go.name = def.PrefabName;
            SceneNameCensus.Note(def.PrefabName);

            // FORCED, not inherited. Instantiate copies activeSelf, so a room whose
            // author left the root deactivated in Unity would hand every clone
            // activeSelf=false - and that fails on the SECOND draft of a day, not the
            // first, because something on the entry path activates the room you walk
            // into. Two rooms were written off as game bugs on exactly that evidence.
            //
            // The old builder was immune by accident: it created its own root and forced
            // this, with the authored prefab as a mere child. Using the prefab AS the
            // root loses that, so the invariant is asserted explicitly. Safe while the
            // holder is inactive - activeInHierarchy stays false, so nothing Awakes.
            go.SetActive(true);

            // Authored in place, exactly like a bundled mesh is authored at its final
            // position. Applying a transform here would put layout in two places.
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale    = Vector3.one;

            PaintBareRenderers(go, def);

            if (def.Room != null)
                AddRoomComponent(go, def.Room);

            var doors = go.transform.Find("_GAMEPLAY/_DOORS");
            var deadEnds = go.transform.Find("_GAMEPLAY/DeadEnds");
            log?.LogInfo(
                $"room '{def.Id}': built from authored prefab '{def.Shell}' - " +
                $"{(doors == null ? 0 : doors.childCount)} door(s), " +
                $"{(deadEnds == null ? 0 : deadEnds.childCount)} dead-end marker(s), " +
                "all authored.");

            return go;
        }

        /// <summary>
        /// The room's fallback material, applied ONLY to renderers the author left bare.
        ///
        /// A prefab that ships its own materials keeps them: overwriting would make a
        /// multi-material room impossible to author, and the room default is a fallback
        /// rather than a policy.
        /// </summary>
        private static void PaintBareRenderers(GameObject root, RoomDefinition def)
        {
            var material = FindMaterial(def.ShellMaterial, def.SourceBundle);
            if (material == null) return;

            var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            var painted = 0;
            for (var i = 0; i < renderers.Length; i++)
            {
                var r = renderers[i];
                if (r == null) continue;
                if (r.sharedMaterials != null && r.sharedMaterials.Length > 0 &&
                    r.sharedMaterials[0] != null) continue;   // author supplied one

                var mats = new Il2CppReferenceArray<Material>(1);
                mats[0] = material;
                r.sharedMaterials = mats;
                painted++;
            }

            if (painted > 0)
                Plugin.Logger?.LogInfo(
                    $"room '{def.Id}': painted {painted} bare renderer(s) with " +
                    $"'{def.ShellMaterial}'.");
        }

        private static void AddRoomComponent(GameObject go, RoomComponentDefinition spec)
        {
            var room = go.AddComponent<Room>();

            room.RoomType  = ParseEnum(spec.RoomType,  global::RoomType.Generic);
            room.WallNorth = ParseEnum(spec.WallNorth, WallType.Closed);
            room.WallSouth = ParseEnum(spec.WallSouth, WallType.Door);
            room.WallEast  = ParseEnum(spec.WallEast,  WallType.Closed);
            room.WallWest  = ParseEnum(spec.WallWest,  WallType.Closed);

            room.RoomSize            = spec.RoomSize;
            room.CornerCase          = spec.CornerCase;
            room.RandomRotation      = spec.RandomRotation;
            room.AlwaysOffExterior   = spec.AlwaysOffExterior;
            room.IndirectOffExterior = spec.IndirectOffExterior;

            // Stock values, read off Corridor and Closet. AffectedByEnableColliders
            // false is what keeps the culling system from touching our colliders.
            room.CullingType               = CullingState.Auto;
            room.AffectedByEnableColliders = false;
            room.EntranceRadius            = spec.EntranceRadius;

            // Empty lists, not null. Stock rooms also report 0 here, so this
            // matches rather than merely avoids a dereference.
            room.Walls  = new Il2CppSystem.Collections.Generic.List<Renderer>();
            room.Floors = new Il2CppSystem.Collections.Generic.List<Renderer>();
        }

        // The `deadend` tag is NOT applied here any more. Dead-end markers are authored
        // content, so the author tags them in Unity like they position them - a tag is two
        // clicks in Tags & Layers, and the empty `tags: []` in a fresh project is nobody
        // having needed one yet, not a limitation.
        //
        // UNVERIFIED and worth settling on the next export round trip: whether a tag
        // applied in the author's project survives the AssetBundle into Blue Prince. Unity
        // serializes a GameObject's tag as a string and the game defines `deadend`, so
        // CompareTag should match - but an untagged marker is INVISIBLE to a neighbouring
        // door's FindClosest, which leaves a doorway into a wall with nothing logged.

        // Layers read off stock doors. Interaction and drafting were observed
        // working with everything on layer 0, so these are cosmetic as far as is
        // known — but they cost nothing and match the game.
        private const int LayerClickable = 10;   // "Clickable"
        private const int LayerLight1    = 11;   // "Light Layer 1"

        /// <summary>
        /// Cache of templates already found, keyed by name.
        ///
        /// POSITIVE RESULTS ONLY, and that asymmetry is the whole safety
        /// argument. FsmTemplates are ScriptableObject ASSETS, so one that exists
        /// keeps existing and keeps being the same object — caching a hit cannot
        /// go stale. Caching a MISS could: a template that is not resident yet
        /// because nothing referencing it has loaded would be remembered as
        /// absent forever, and the symptom is a door built with no logic in it and
        /// a validator confidently reporting why. So a miss re-scans, every time.
        ///
        /// Never cleared on scene load, deliberately — assets outlive scenes, and
        /// clearing would reintroduce the per-scene scan this removes.
        /// </summary>
        private static readonly Dictionary<string, FsmTemplate> _templateCache =
            new Dictionary<string, FsmTemplate>();

        public static FsmTemplate FindFsmTemplate(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;

            // A destroyed entry compares equal to null through the interop
            // wrapper, so check rather than trust the dictionary.
            if (_templateCache.TryGetValue(name, out var cached) && cached != null)
                return cached;

            var all = Resources.FindObjectsOfTypeAll<FsmTemplate>();
            if (all == null) return null;

            for (var i = 0; i < all.Length; i++)
            {
                var t = all[i];
                if (t != null && t.name == name)
                {
                    _templateCache[name] = t;
                    return t;
                }
            }
            return null;
        }

        /// <summary>
        /// Find a material by name.
        ///
        /// Reliable in a way mesh lookup is NOT: materials are single shared
        /// instances referenced by every room that uses them (one
        /// Bequest__MasterMaterial across 38 doors), whereas meshes are
        /// duplicated per room and only resident once a room using them has been
        /// placed.
        /// </summary>
        public static Material FindMaterial(string name, string ownerBundle = null)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;

            // BUNDLE FIRST. A mod that ships its own material means that one,
            // and the game has ~hundreds of materials whose names it does not
            // control - so resolving the game first would let an unlucky name
            // collision silently substitute stock art for the author's own.
            // The reverse mistake is harmless: a name only the game defines
            // still falls through.
            var bundled = BundleLoader.FindMaterial(name, ownerBundle);
            if (bundled != null) return bundled;

            var all = Resources.FindObjectsOfTypeAll<Material>();
            if (all == null) return null;

            for (var i = 0; i < all.Length; i++)
            {
                var m = all[i];
                if (m != null && m.name == name) return m;
            }
            return null;
        }

        /// <summary>
        /// A valid but empty Fsm. EMPTY ARRAYS, NOT NULL — assigning
        /// PlayMakerFSM.Fsm always calls Fsm.Init, which dereferences these.
        /// </summary>
        private static Fsm NewEmptyFsm()
        {
            var fsm = new Fsm();
            fsm.name              = "FSM";
            fsm.states            = new Il2CppReferenceArray<FsmState>(0);
            fsm.events            = new Il2CppReferenceArray<FsmEvent>(0);
            fsm.globalTransitions = new Il2CppReferenceArray<FsmTransition>(0);
            fsm.variables         = new FsmVariables();
            return fsm;
        }

        /// <summary>
        /// The engine: a GameObject under The Room Engines carrying one
        /// PlayMakerFSM with no states and no transitions. A pure data record.
        /// </summary>
        public static GameObject CreateEngine(RoomDefinition def, GameObject prefab,
                                              GameObject rotator, SceneRefs refs,
                                              out PlayMakerFSM fsmComponent)
        {
            var go = new GameObject(def.EngineName);
            SceneNameCensus.Note(def.EngineName);
            go.SetActive(false);

            fsmComponent = go.AddComponent<PlayMakerFSM>();

            var fsm = NewEmptyFsm();
            var vars = new FsmVariables();

            var gameObjectVars = new Il2CppReferenceArray<FsmGameObject>(2);
            gameObjectVars[0] = MakeGameObjectVar("Room Prefab",   prefab);
            gameObjectVars[1] = MakeGameObjectVar("RotatorTarget", rotator);
            vars.GameObjectVariables = gameObjectVars;

            var strings = new List<FsmString>();
            strings.Add(MakeStringVar("RARITY", def.Rarity));
            AddIfPresent(strings, "ROOM NAME",   def.RoomName);
            AddIfPresent(strings, "HEADLINE",    def.HeadlineText);
            AddIfPresent(strings, "DESCRIPTION", def.Description);
            AddIfPresent(strings, "TYPE",        def.TypeText);

            var stringVars = new Il2CppReferenceArray<FsmString>(strings.Count);
            for (var i = 0; i < strings.Count; i++)
                stringVars[i] = strings[i];
            vars.StringVariables = stringVars;

            // THE ENGINE IS READ AS WELL AS RoomTemplate, AND THEY ARE NOT THE SAME SOURCE.
            //
            // Setting RoomTemplate.GemCost is NOT enough. A room built without these
            // drafted for FREE and showed no price in the room directory, while
            // RoomDatabase happily reported GemCost=1 the whole time - because the deck
            // builder reads the TEMPLATE and the card/directory read the ENGINE. Measured
            // 2026-08-09 on the live game: every stock engine sampled (KITCHEN, NURSERY)
            // carries exactly these two ints and these two bools, and a generated engine
            // carried zero of either.
            //
            // The other three are at their stock values rather than omitted. Nothing in
            // this API models a rarity override or pool removal, so there is no definition
            // field to read them from - but shipping an engine that is SHAPED like a stock
            // one costs nothing and avoids the next instance of this same bug, where a
            // reader assumes a variable exists because it always has.
            var intVars = new Il2CppReferenceArray<FsmInt>(2);
            intVars[0] = MakeIntVar("GEM COST", def.GemCost);
            intVars[1] = MakeIntVar("RARITY OVERRIDE", 0);
            vars.IntVariables = intVars;

            var boolVars = new Il2CppReferenceArray<FsmBool>(2);
            boolVars[0] = MakeBoolVar("POOL REMOVAL", false);
            boolVars[1] = MakeBoolVar("RARITY OVERRIDE IGNORE", false);
            vars.BoolVariables = boolVars;

            // THE EIGHT ENGINE TEXTURES. The game picks one by the room's drafted
            // orientation: a titled CARD per facing, and a smaller MAP TILE per facing
            // (the engine's own variable names for the latter end in `_textless`).
            //
            // Measured over all 172 stock engines carrying texture variables: 169 fill
            // all eight, 124 use eight fully DISTINCT textures, and 675 of 688
            // card/tile pairs hold different objects. Cards are 512x512, tiles 256x256.
            // Stock names the two the same - 'aquarium-n' is both - which our bundles
            // cannot do, since BundleLoader resolves by name and keeps the first match.
            // Hence eight named fields rather than any convention.
            var texNames = new[]
            {
                "NORTH", "SOUTH", "EAST", "WEST",
                "NORTH_textless", "SOUTH_textless", "EAST_textless", "WEST_textless"
            };

            var resolved = new Texture[texNames.Length];
            var named = 0;
            var anyResolved = false;
            for (var i = 0; i < texNames.Length; i++)
            {
                var name = def.ExplicitTextureFor(texNames[i]);
                if (!string.IsNullOrWhiteSpace(name))
                {
                    var t = BundleLoader.FindTexture(name, def.SourceBundle);
                    if (t != null) { resolved[i] = t; named++; anyResolved = true; continue; }

                    Plugin.Logger?.LogWarning(
                        $"room '{def.Id}': texture '{name}' named for {texNames[i]} is not in the " +
                        "bundle. Check it is referenced by the room so it ships.");
                }

                // A MAP TILE with no art of its own degrades to ITS OWN FACING'S card,
                // so it shows the right picture at the wrong size rather than the wrong
                // picture. This is the ONLY fallback - a card with no art stays null and
                // renders blank, which is what the game does with a null slot anyway
                // (three stock rooms ship one).
                if (!texNames[i].EndsWith("_textless", System.StringComparison.Ordinal)) continue;

                var facing = texNames[i].Substring(0, texNames[i].Length - 9);
                var cardName = def.ExplicitTextureFor(facing);
                if (string.IsNullOrWhiteSpace(cardName)) continue;

                var ct = BundleLoader.FindTexture(cardName, def.SourceBundle);
                if (ct != null) { resolved[i] = ct; anyResolved = true; }
            }

            if (anyResolved)
            {
                var textureVars = new Il2CppReferenceArray<FsmTexture>(texNames.Length);
                for (var i = 0; i < texNames.Length; i++)
                {
                    var tv = new FsmTexture(texNames[i]);
                    tv.Value = resolved[i];
                    textureVars[i] = tv;
                }
                vars.TextureVariables = textureVars;

                Plugin.Logger?.LogInfo(
                    $"room '{def.Id}': engine art set on {texNames.Length} texture variable(s) - " +
                    $"{named} named, {texNames.Length - named} left to fall back or blank.");
            }
            else
            {
                Plugin.Logger?.LogWarning(
                    $"room '{def.Id}': no card or map art resolved; its card and map tile " +
                    "will render blank.");
            }

            fsm.variables = vars;
            fsmComponent.Fsm = fsm;

            go.transform.SetParent(refs.RoomSources.transform, false);
            go.SetActive(true);

            return go;
        }

        /// <summary>
        /// Card texture for one of the engine's eight orientation variables.
        ///
        /// The game's own art is named by orientation - closet-n, closet-e,
        /// closet-s, closet-w - so a room whose Icon follows that convention gets
        /// the rest derived for free: 'firelitcave-n' implies 'firelitcave-e' and
        /// 'firelitcave-n-textless'. Anything that does not resolve falls back to
        /// Icon itself, so a room that ships a single texture behaves exactly as it
        /// did before this existed, and a room that ships four but no textless
        /// variants gets the titled card in those slots rather than nothing.
        ///
        /// Deriving by NAME rather than adding eight manifest fields keeps the
        /// schema unchanged; the cost is that the textures must still be packed
        /// into the bundle explicitly, since nothing references them.
        /// </summary>
        /// <returns>true if a record was added, false if one already existed.</returns>
        public static bool RegisterInDatabase(RoomDefinition def, GameObject engine,
                                              PlayMakerFSM engineFsm, GameObject prefab,
                                              SceneRefs refs)
        {
            // Idempotent pre-check: PopulateDatabase() is deferred, so the room
            // may already be registered by the time we look.
            if (refs.Database.GetRoom(engine) != null)
                return false;

            var record = new RoomTemplate();
            record.SourceGameobject = engine;
            record.SourceFSM        = engineFsm;   // null here = silent softlock on the draft screen
            record.Prefab           = prefab;
            record.Headline         = string.IsNullOrEmpty(def.HeadlineText) ? def.EngineName : def.HeadlineText;
            record.BaseRarity       = def.BaseRarity;
            record.GemCost          = def.GemCost;
            record.IsDeadEnd        = def.IsDeadEnd;

            // Draft-card art. Optional: without it the card renders blank white,
            // which is a cosmetic result rather than a failure.
            //
            // PrimaryIcon, not Icon: a schema 3 room may name its eight facings and
            // skip the legacy Icon field entirely, and it should not get a blank
            // database record for doing the newer thing. It falls back to the north
            // card, which is the one a single-image room would have used anyway.
            var icon = BundleLoader.FindTexture(def.PrimaryIcon, def.SourceBundle);
            if (icon != null)
            {
                record.Icon = icon;
                Plugin.Logger?.LogInfo($"room '{def.Id}': card icon from bundled texture '{def.PrimaryIcon}'.");
            }
            else if (!string.IsNullOrWhiteSpace(def.PrimaryIcon))
            {
                Plugin.Logger?.LogWarning(
                    $"room '{def.Id}': icon '{def.PrimaryIcon}' is not available; the draft card will be blank.");
            }

            refs.Database.AddRoom(record);
            return true;
        }

        public static int RegisterInPools(RoomDefinition def, GameObject engine)
        {
            var added = 0;
            if (def.Pools == null) return 0;

            var weight = def.RoomCount < 1 ? 1 : def.RoomCount;

            for (var i = 0; i < def.Pools.Count; i++)
            {
                var pools = SceneRefs.FindPools(def.Pools[i]);
                for (var j = 0; j < pools.Count; j++)
                {
                    var list = pools[j].arrayList;
                    if (list == null) continue;

                    for (var k = 0; k < weight; k++)
                        list.Add(engine);

                    added += weight;
                }
            }
            return added;
        }

        /// <summary>
        /// Take an engine back OUT of every picker list it was added to.
        ///
        /// Pools only. The engine object and its RoomDatabase record are left
        /// standing, deliberately: an engine that is in no pool can never be
        /// drawn, so removal from the lists is sufficient to make a room
        /// unavailable, and it avoids the one genuinely dangerous teardown in
        /// this system. Destroying an engine whose RoomTemplate is still in the
        /// database leaves a record whose SourceGameobject is gone, and every
        /// GetRoomByName call then throws - including the game's own.
        ///
        /// Removal is by IDENTITY, not by name. Several engines can share a
        /// name, and pool entries are the engine GameObjects themselves.
        /// </summary>
        public static int RemoveFromPools(RoomDefinition def, GameObject engine)
        {
            var removed = 0;
            if (def?.Pools == null || engine == null) return 0;

            for (var i = 0; i < def.Pools.Count; i++)
            {
                var pools = SceneRefs.FindPools(def.Pools[i]);
                for (var j = 0; j < pools.Count; j++)
                {
                    var list = pools[j].arrayList;
                    if (list == null) continue;

                    // Backwards: removing shifts every later index down, and a
                    // forward loop would skip the entry after each hit. With
                    // poolWeight above 1 the same engine appears several times
                    // in one list, so that skip is not hypothetical.
                    for (var k = list.Count - 1; k >= 0; k--)
                    {
                        var o = list[k];
                        if (o == null) continue;
                        var go = o.TryCast<GameObject>();
                        if (go == null || go.GetInstanceID() != engine.GetInstanceID()) continue;
                        list.RemoveAt(k);
                        removed++;
                    }
                }
            }
            return removed;
        }

        private static GameObject NewChild(Transform parent, string name, int layer = 0)
        {
            var go = new GameObject(name);

            // Every door node, dead-end marker and container the API creates
            // funnels through here, so this one call is what keeps the name
            // census accurate across an apply pass - and a stale census would
            // mean a MISSED collision between two of our own rooms, silently.
            SceneNameCensus.Note(name);
            go.transform.SetParent(parent, false);
            if (layer != 0) go.layer = layer;
            return go;
        }

        private static FsmGameObject MakeGameObjectVar(string name, GameObject value)
        {
            var v = new FsmGameObject(name);
            v.Value = value;
            return v;
        }

        private static FsmString MakeStringVar(string name, string value)
        {
            var v = new FsmString(name);
            v.Value = value ?? string.Empty;
            return v;
        }

        // NAME GOES IN THE CONSTRUCTOR. Assigning `.Name` afterwards silently does not
        // take: a live probe that built these with `v.Name = "GEM COST"` produced two
        // variables with the right VALUES and empty names, which reads as "the variable
        // is there" in a dump that only prints values.
        private static FsmInt MakeIntVar(string name, int value)
        {
            var v = new FsmInt(name);
            v.Value = value;
            return v;
        }

        private static FsmBool MakeBoolVar(string name, bool value)
        {
            var v = new FsmBool(name);
            v.Value = value;
            return v;
        }

        private static void AddIfPresent(List<FsmString> into, string name, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            into.Add(MakeStringVar(name, value));
        }

        private static T ParseEnum<T>(string value, T fallback) where T : struct
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            return System.Enum.TryParse<T>(value, true, out var parsed) ? parsed : fallback;
        }

        private static Vector3 ToVector3(float[] a, Vector3 fallback)
        {
            if (a == null || a.Length < 3) return fallback;
            return new Vector3(a[0], a[1], a[2]);
        }
    }
}

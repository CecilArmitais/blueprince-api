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
        // ---------------------------------------------------------------
        // Door geometry, measured off the stock Corridor doors.
        // ---------------------------------------------------------------

        /// <summary>How far a door sits from room centre. Stock rooms cluster at
        /// ~4.3 (spread 4.0-4.9) for a 10x10 room with walls at +-5.</summary>
        private const float DoorInset = 4.326f;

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
        /// The room's 3D presence. Parented to the inactive holder and then
        /// activated, so it reads activeSelf=true / activeInHierarchy=false —
        /// exactly what a stock template reports.
        /// </summary>
        public static GameObject CreatePrefab(RoomDefinition def)
        {
            var go = new GameObject(def.PrefabName);
            SceneNameCensus.Note(def.PrefabName);

            // Order matters: deactivate, park under the holder, then reactivate.
            // From here activeInHierarchy is false, so nothing added below can
            // Awake, while activeSelf is true so clones spawn active.
            go.SetActive(false);
            go.transform.SetParent(Holder, false);
            go.SetActive(true);

            if (!string.IsNullOrWhiteSpace(def.Shell))
                AddShell(go, def);

            if (def.Room != null)
                AddRoomComponent(go, def.Room);

            // _GAMEPLAY, at IDENTITY. Stock rooms nest both _DOORS and DeadEnds
            // under it - the objects that describe which side is what - and an
            // earlier version of this builder put them at the room root instead,
            // to dodge _GAMEPLAY's authoring rotation. That was the wrong fix:
            // the rotation is avoidable by creating the container at identity,
            // which 17 stock templates already do (76 use 180, 4 use 270), while
            // OMITTING the level changes the path every one of those objects
            // lives at.
            var gameplay = NewChild(go.transform, "_GAMEPLAY");

            if (def.Doors != null && def.Doors.Count > 0)
                AddDoors(gameplay, def);

            AddDeadEndMarkers(gameplay, def);

            return go;
        }

        /// <summary>
        /// Instantiate a bundled prefab as the room's static contents.
        ///
        /// This is the only path by which AUTHORED LAYOUT reaches the game: a
        /// prefab carries its hierarchy and every child transform, where a mesh
        /// carries vertices and nothing else.
        ///
        /// Instantiated at identity, deliberately — the prefab is authored in
        /// place, exactly like a bundled mesh is authored at its final position.
        /// Applying a transform here would mean layout lived in two places.
        ///
        /// Instantiated into the ALREADY-INACTIVE prefab, so nothing on it can
        /// run during construction.
        /// </summary>
        private static void AddShell(GameObject prefab, RoomDefinition def)
        {
            var log = Plugin.Logger;

            var shell = BundleLoader.FindPrefab(def.Shell, def.SourceBundle);
            if (shell == null)
            {
                // An ERROR, not a warning, since schema 2: the shell carries the
                // room's floor and its colliders, so a room without it is not
                // "plain" - it is a hole the player falls through into the next
                // day. The one time this fired for real, the cause was an asset
                // NAME COLLISION inside the bundle: the prefab and the manifest
                // TextAsset were both named after the room id, the loader kept
                // the first, and FindPrefab found a TextAsset. The duplicate-name
                // warning at bundle load is the companion symptom to look for.
                log?.LogError(
                    $"room '{def.Id}': shell prefab '{def.Shell}' is not available " +
                    "(bundle missing, still loading, name wrong, or shadowed by a " +
                    "same-named asset - check for a duplicate-name warning at bundle " +
                    "load). The room has NO GEOMETRY AND NO FLOOR; the player will " +
                    "fall through it.");
                return;
            }

            var instance = Object.Instantiate(shell, prefab.transform, false);
            instance.name = "Shell";
            instance.transform.localPosition = Vector3.zero;
            instance.transform.localRotation = Quaternion.identity;
            instance.transform.localScale    = Vector3.one;

            // Only for renderers the author left BARE. A shell that ships its
            // own materials keeps them: overwriting would make it impossible to
            // author a multi-material room, and the room's default is meant as a
            // fallback, not a policy.
            var material = FindMaterial(def.ShellMaterial, def.SourceBundle);
            var renderers = instance.GetComponentsInChildren<MeshRenderer>(true);
            var painted = 0;
            if (material != null)
            {
                for (var i = 0; i < renderers.Length; i++)
                {
                    var r = renderers[i];
                    if (r == null) continue;
                    if (r.sharedMaterials != null && r.sharedMaterials.Length > 0 &&
                        r.sharedMaterials[0] != null) continue;   // author supplied one, leave it

                    var mats = new Il2CppReferenceArray<Material>(1);
                    mats[0] = material;
                    r.sharedMaterials = mats;
                    painted++;
                }
            }

            log?.LogInfo(
                $"room '{def.Id}': shell '{def.Shell}' instantiated - " +
                $"{instance.transform.childCount} child object(s), " +
                $"{renderers.Length} renderer(s), {painted} given the '{def.ShellMaterial}' material.");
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

        /// <summary>
        /// Local position and Y rotation for a door, in ROOM SPACE.
        ///
        /// In room space the convention is ordinary: +Z north, +X east, all
        /// doors facing inward.
        ///
        /// DO NOT use the offsets quoted in the room-anatomy notes directly —
        /// those are measured inside `_GAMEPLAY`, which carries its own rotation
        /// (180 on 76 templates, 0 on 17, 270 on 4). Cancelling "the 180" is
        /// right for most rooms and mirrors every door on the rest.
        ///
        /// WE DO NOT REPRODUCE THE STOCK ROTATION STACKS, DELIBERATELY. Survey
        /// found stock rooms distributing door orientation across several
        /// layers — a room root counter-rotated 180 (`Entrance Hall`), a
        /// door-container node rotated 90 (`Vestibule`, `Tunnel`), and in one
        /// case a `Tile Rotator` at 270 (`Rotunda`) — with no single frame in
        /// which all 185 surveyed door names read correctly. Treat that as an
        /// artifact of how the game was developed, not a convention to match.
        /// Naming a door for its wall and placing it on that wall in room space
        /// is sufficient: the rotator orients the room at placement, and this is
        /// verified in game — a drafted room's doors render, hinge and walk
        /// correctly after rotation.
        ///
        /// <paramref name="spec"/> supplies inset and lateral offset; see
        /// DoorDefinition for the sign rule.
        /// </summary>
        private static bool TryDoorPlacement(DoorDefinition spec, out Vector3 pos, out float rotY)
        {
            var inset  = spec.Inset;
            var offset = spec.Offset;

            // Positive offset runs CLOCKWISE seen from above, which is also "to
            // your right when facing the door from the room's centre". One sign
            // rule for all four walls.
            switch ((spec.Direction ?? string.Empty).Trim().ToUpperInvariant())
            {
                case "N": pos = new Vector3( offset, 0f,  inset); rotY = 180f; return true;
                case "S": pos = new Vector3(-offset, 0f, -inset); rotY =   0f; return true;
                case "E": pos = new Vector3( inset,  0f, -offset); rotY = 270f; return true;
                case "W": pos = new Vector3(-inset,  0f,  offset); rotY =  90f; return true;
            }
            pos = Vector3.zero;
            rotY = 0f;
            return false;
        }

        private static void AddDoors(GameObject parent, RoomDefinition def)
        {
            var log = Plugin.Logger;

            // _DOORS sits under _GAMEPLAY, matching stock. It used to sit at the
            // room root to avoid _GAMEPLAY's authoring rotation - which worked
            // for the door itself and broke anything that locates a room's sides
            // by path. Our _GAMEPLAY is created at identity, so the rotation is
            // avoided without losing the level.
            var doorsRoot = NewChild(parent.transform, "_DOORS");

            for (var i = 0; i < def.Doors.Count; i++)
            {
                var spec = def.Doors[i];
                if (spec == null) continue;

                if (!TryDoorPlacement(spec, out var pos, out var rotY))
                {
                    log?.LogError($"room '{def.Id}': door direction '{spec.Direction}' is not N/S/E/W; skipped.");
                    continue;
                }

                BuildDoor(doorsRoot.transform, spec, def, pos, rotY);
            }
        }

        /// <summary>
        /// A "&lt;DIR&gt; DeadEnd" marker for every side that is NOT a door.
        ///
        /// Measured on live placed rooms: `Nook` (NClosed/SDoor/EClosed/WDoor)
        /// carries `N DeadEnd` and `E DeadEnd`; `Parlor`
        /// (NWindow/SDoor/EWindow/WDoor) carries the same two. So the rule is
        /// every side that is not a DOOR - a Window gets one as well - and the
        /// marker sits at the wall midpoint, 5 units out on that axis.
        ///
        /// They are EMPTY TRANSFORMS. Not a single component between them, on
        /// any room examined. Whatever reads them reads position and name.
        ///
        /// Stock rooms nest these as _GAMEPLAY/DeadEnds. We put DeadEnds
        /// directly under the root, because our rooms deliberately do not
        /// reproduce _GAMEPLAY's authoring rotation - and it is the ROOM-space
        /// position that matters, which is what is set here.
        ///
        /// WHY THIS MATTERS: every stock room has them and ours had none. The
        /// game removes door objects at placement when they lead nowhere - Nook
        /// declares two door walls and its placed instance keeps one - so a room
        /// that cannot describe its closed sides is missing half of that
        /// contract.
        /// </summary>
        private static void AddDeadEndMarkers(GameObject parent, RoomDefinition def)
        {
            // With no Room component there is no wall configuration to read, so
            // there is nothing to mark.
            if (def.Room == null) return;

            var container = NewChild(parent.transform, "DeadEnds");
            var made = 0;

            made += MaybeDeadEnd(container.transform, "N", def.Room.WallNorth, new Vector3(0f, 0f,  5f));
            made += MaybeDeadEnd(container.transform, "S", def.Room.WallSouth, new Vector3(0f, 0f, -5f));
            made += MaybeDeadEnd(container.transform, "E", def.Room.WallEast,  new Vector3( 5f, 0f, 0f));
            made += MaybeDeadEnd(container.transform, "W", def.Room.WallWest,  new Vector3(-5f, 0f, 0f));

            var tagged = 0;
            for (var i = 0; i < container.transform.childCount; i++)
            {
                var child = container.transform.GetChild(i);
                if (child != null && child.CompareTag(DeadEndTag)) tagged++;
            }

            // Report TAGGED, not just created. The previous version logged a
            // correct-looking count while every marker was invisible to the
            // search that matters.
            Plugin.Logger?.LogInfo(
                $"room '{def.Id}': {made} dead-end marker(s) for the non-door sides, " +
                $"{tagged} carrying the '{DeadEndTag}' tag.");
        }

        private static int MaybeDeadEnd(Transform parent, string dir, string wall, Vector3 pos)
        {
            // Anything that is not a Door gets one, Window included.
            if (string.Equals(wall, "Door", System.StringComparison.OrdinalIgnoreCase)) return 0;

            var go = NewChild(parent, dir + " DeadEnd");
            go.transform.localPosition = pos;

            // THE TAG IS THE WHOLE MECHANISM. A neighbouring door decides whether
            // it is blocked with FindClosest(withTag: "deadend") followed by a
            // distance test - not by names, paths, colliders or wall metadata. An
            // untagged marker is invisible to that search, so the neighbour
            // concludes the way is open and leaves a doorway into a wall.
            //
            // Measured: every stock marker (Closet N/E/W, Nook N/E, Chapel N)
            // carries this tag; the DeadEnds CONTAINER does not, and neither does
            // the DeadEndFinder. Only the per-side markers.
            try
            {
                go.tag = DeadEndTag;
            }
            catch (System.Exception ex)
            {
                // Setting an undefined tag throws. It is defined in Blue Prince,
                // but say so loudly rather than shipping silent markers - a
                // missing tag looks exactly like nothing being wrong.
                Plugin.Logger?.LogError(
                    $"could not tag '{go.name}' as '{DeadEndTag}' - {ex.GetType().Name}: {ex.Message}. " +
                    "Neighbouring doors will not detect this side as blocked.");
            }
            return 1;
        }

        /// <summary>The tag a neighbouring door's FindClosest searches for.</summary>
        private const string DeadEndTag = "deadend";

        /// <summary>
        /// Reproduce the stock door skeleton. The names and nesting ARE the
        /// interface PlayMaker resolves against, and the transforms and collider
        /// bounds are authored values that cannot be derived.
        /// </summary>
        private static void BuildDoor(Transform doorsRoot, DoorDefinition spec,
                                      RoomDefinition def, Vector3 pos, float rotY)
        {
            var log = Plugin.Logger;

            var door = NewChild(doorsRoot, spec.Direction + " Door");
            door.transform.localPosition = pos;
            door.transform.localRotation = Quaternion.Euler(0f, rotY, 0f);

            // --- frame, and the two jamb colliders ------------------------
            var frame = NewChild(door.transform, "Door Frame Industrial", LayerLight1);
            frame.transform.localPosition = new Vector3(0.027f, -0.014f, -0.149f);
            frame.transform.localScale    = new Vector3(0.98f, 1.00f, 0.75f);

            // The frame does NOT swing - it is a sibling of Door Code, not a
            // child of the panel. Optional: 33 stock doors have colliders here
            // and no mesh at all, so an absent frame mesh is a supported
            // configuration rather than a degraded one.
            var frameMesh = BundleLoader.FindMesh(spec.FrameMesh, def.SourceBundle);
            if (frameMesh != null)
            {
                var fmf = frame.AddComponent<MeshFilter>();
                var fmr = frame.AddComponent<MeshRenderer>();
                fmf.sharedMesh = frameMesh;
                ApplyMaterial(fmr, spec.FrameMaterial, def.SourceBundle);
            }
            else if (!string.IsNullOrWhiteSpace(spec.FrameMesh))
            {
                log?.LogWarning(
                    $"room '{def.Id}': frameMesh '{spec.FrameMesh}' is not available " +
                    "(bundle missing, still loading, or the name is wrong); the frame will be " +
                    "invisible but its jamb colliders still apply.");
            }

            var jambs = NewChild(frame.transform, "Frame Colliders");
            jambs.transform.localPosition = new Vector3(0.019f, 1.379f, -0.733f);
            jambs.transform.localScale    = new Vector3(1.24f, 1.00f, 1.66f);

            // Thin uprights either side of the opening. Built as DEFAULT 1x1x1
            // boxes these become solid cubes at authored offsets, which is what
            // filled an early test room with invisible blocks.
            var jambA = jambs.AddComponent<BoxCollider>();
            jambA.size   = new Vector3(0.133f, 2.846f, 0.220f);
            jambA.center = new Vector3(-0.572f, 0f, 0.383f);
            var jambB = jambs.AddComponent<BoxCollider>();
            jambB.size   = new Vector3(0.129f, 2.846f, 0.189f);
            jambB.center = new Vector3(0.529f, 0f, 0.395f);

            // --- Door Code: the interaction volume ------------------------
            var code = NewChild(door.transform, "Door Code", LayerClickable);
            code.transform.localPosition = new Vector3(-0.682f, 0.345f, -0.645f);
            code.transform.localScale    = new Vector3(1.26f, 1.02f, 1.00f);

            // isTrigger is NOT optional. Built solid this single collider walls
            // off the doorway on its own, while everything still looks correct.
            var codeBox = code.AddComponent<BoxCollider>();
            codeBox.size      = new Vector3(1.223f, 2.470f, 0.187f);
            codeBox.center    = new Vector3(0.576f, 0.889f, 0.448f);
            codeBox.isTrigger = true;

            AttachFsmStub(code, DoorDefinition.DoorFsmTemplate, def.Id, "Door Code");

            // --- Door Quads: the panel that swings ------------------------
            // Its ORIGIN is the hinge. It carries the renderer but no mesh of
            // its own; see Panel Visual below.
            var quads = NewChild(code.transform, "Door Quads", LayerLight1);
            quads.transform.localPosition = new Vector3(0.088f, 0.874f, 0.485f);
            quads.transform.localScale    = new Vector3(0.78f, 0.98f, 0.60f);
            AttachFsmStub(quads, DoorDefinition.DoorModelTemplate, def.Id, "Door Quads");

            // NO RETUNING HERE. DoorTuner used to edit this door's copy of the panel
            // FSM from four traits, and the edits never reached play: a templated FSM
            // rebuilds from its template on a FRESH Init, and drafting the room does
            // exactly that. Measured - scratch_room's E Door carries a 90 degree handle
            // on the template and its drafted clone reads the stock 36.
            //
            // Per-door values cannot coexist with a template link across instantiation.
            // Reaching play needs an UNTEMPLATED FSM document, which the importer
            // supports today and the editor will generate; see ROADMAP, "Editor UI
            // refinement".
            WarnIgnoredDoorTraits(spec, def.Id);

            // THE HINGE OFFSET LIVES IN THE MESH, not the transform. A stock
            // door's geometry is baked with bounds.center.x = +0.607 so that
            // Door Quads' origin lands on the hinge edge and the panel hangs off
            // it. A mesh centred on its own origin straddles the pivot: the door
            // sits off-centre in the doorway and spins about its middle instead
            // of swinging. Until a room ships its own art, a child transform
            // carries the offset and reproduces the stock bounds exactly
            // (extents 0.627 x 1.264 x 0.049, doubled to a unit cube's scale).
            var bundleMesh = BundleLoader.FindMesh(spec.PanelMesh, def.SourceBundle);

            if (bundleMesh != null || spec.PlaceholderPanel)
            {
                var panel = NewChild(quads.transform, "Panel Visual", LayerLight1);

                var mf = panel.AddComponent<MeshFilter>();
                var mr = panel.AddComponent<MeshRenderer>();
                ApplyMaterial(mr, spec.PanelMaterial, def.SourceBundle);

                if (bundleMesh != null)
                {
                    // A bundle mesh carries its own dimensions AND hinge offset,
                    // exactly as the stock meshes do, so the child stays at
                    // identity. Applying the placeholder's corrective transform
                    // here would offset it twice.
                    mf.sharedMesh = bundleMesh;
                }
                else
                {
                    // A primitive is centred on its own origin, so the offset and
                    // size have to be carried on the transform instead.
                    mf.sharedMesh = PrimitiveCube();
                    panel.transform.localPosition = new Vector3(0.607f, 0.010f, -0.006f);
                    panel.transform.localScale    = new Vector3(1.254f, 2.528f, 0.098f);

                    if (!string.IsNullOrWhiteSpace(spec.PanelMesh))
                    {
                        Plugin.Logger?.LogWarning(
                            $"room '{def.Id}': panelMesh '{spec.PanelMesh}' is not available " +
                            "(bundle missing, still loading, or the name is wrong); " +
                            "using the placeholder slab instead.");
                    }
                }
            }

            var doorCollider = NewChild(quads.transform, "DOOR COLLIDER");
            doorCollider.transform.localPosition = new Vector3(-0.112f, -0.889f, -0.746f);
            doorCollider.transform.localScale    = new Vector3(1.28f, 1.02f, 1.66f);
            var solid = doorCollider.AddComponent<BoxCollider>();
            solid.size   = new Vector3(1.000f, 2.481f, 0.217f);
            solid.center = new Vector3(0.558f, 0.894f, 0.454f);

            // HANDLE. Created AFTER "DOOR COLLIDER" deliberately: the door-model
            // FSM finds it with GetChild, a POSITIONAL lookup, and stock panels
            // order their children DOOR COLLIDER, Handle, OUT_<panel>. Emitting
            // them in another order risks the FSM tweening the wrong object.
            // The exact index was not read out of the action - only that
            // GetChild is the mechanism - so matching stock order is treated as
            // a requirement, not a preference.
            var handle = NewChild(quads.transform, "Handle", LayerLight1);
            handle.transform.localPosition = new Vector3(1.129f, -0.015f, 0.107f)
                                           + ToVector3(spec.HandleOffset, Vector3.zero);
            handle.transform.localScale    = new Vector3(1.00f, 1.00f, 1.15f);

            // The FSM turns this node about its OWN origin, so the mesh must be
            // authored around the axis it should twist on.
            var handleMesh = BundleLoader.FindMesh(spec.HandleMesh, def.SourceBundle);
            if (handleMesh != null)
            {
                var hmf = handle.AddComponent<MeshFilter>();
                var hmr = handle.AddComponent<MeshRenderer>();
                hmf.sharedMesh = handleMesh;
                ApplyMaterial(hmr, spec.HandleMaterial, def.SourceBundle);
            }
            else if (!string.IsNullOrWhiteSpace(spec.HandleMesh))
            {
                log?.LogWarning(
                    $"room '{def.Id}': handleMesh '{spec.HandleMesh}' is not available " +
                    "(bundle missing, still loading, or the name is wrong); the handle node " +
                    "still exists and is still tweened, it is simply invisible.");
            }

            // --- dead-end detection ---------------------------------------
            var finder = NewChild(door.transform, "DeadEndFinder");
            finder.transform.localPosition = new Vector3(0.010f, 0f, -0.691f);
            finder.transform.localScale    = new Vector3(1.11f, 1f, 1f);
            AttachFsmStub(finder, DoorDefinition.DeadEndFinderTemplate, def.Id, "DeadEndFinder");

            Plugin.Logger?.LogInfo(
                $"room '{def.Id}': {spec.Direction} door built at " +
                $"({pos.x:F3},{pos.y:F3},{pos.z:F3}) rotY={rotY:F0}; " +
                "3 FSM stubs (doorfsm-new, Basic Door B, deadendfinder).");
        }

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

        private static void ApplyMaterial(MeshRenderer renderer, string materialName, string ownerBundle = null)
        {
            var material = FindMaterial(materialName, ownerBundle);
            if (material == null)
            {
                Plugin.Logger?.LogWarning(
                    $"material '{materialName}' not found; renderer will use the default " +
                    "(usually magenta under URP).");
                return;
            }

            var mats = new Il2CppReferenceArray<Material>(1);
            mats[0] = material;
            renderer.sharedMaterials = mats;
        }

        private static Mesh PrimitiveCube()
        {
            return Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        }

        /// <summary>Bundle mesh lookup, exposed so the validator can report on a
        /// named mesh without duplicating the resolution rule.</summary>
        public static Mesh FindMeshFromBundles(string assetName, string ownerBundle = null)
        {
            return BundleLoader.FindMesh(assetName, ownerBundle);
        }

        /// <summary>
        /// Attach a templated FSM to an object that is still dormant.
        /// </summary>
        /// <summary>
        /// Attach an FSM as a TEMPLATE STUB - a document that names a template and carries
        /// no graph of its own.
        ///
        /// This replaced a bespoke `AttachTemplate` helper, and the change is smaller than
        /// it looks: a templated component rebuilds from its template on Init either way,
        /// so the door behaves identically. What it buys is one code path instead of two.
        /// Every FSM this API creates now goes through FsmImport, so the stub gets the
        /// same treatment as any other document - Unity message proxies wired, `enabled`
        /// honoured, problems reported the same way.
        ///
        /// A door's three FSMs are ~660 bytes as stubs against ~247 KB as full documents,
        /// and a stub tracks the game's own template rather than freezing a copy of it -
        /// which matters here, because the copy baked into room prefabs is a 71-state
        /// graph that no live door in the game runs.
        /// </summary>
        private static PlayMakerFSM AttachFsmStub(GameObject host, string templateName,
                                                  string roomId, string where)
        {
            var json = "{\"schema\": 2, \"name\": \"FSM\", \"startState\": null,"
                     + " \"description\": null, \"component\": { \"enabled\": true,"
                     + " \"template\": \"" + templateName + "\" }, \"events\": [],"
                     + " \"variables\": [], \"globalTransitions\": [], \"states\": [] }";

            var result = FsmImport.FromJson(json, host);
            if (result.Ok) return result.Component;

            Plugin.Logger?.LogError(
                $"room '{roomId}': could not attach FSM template '{templateName}' to {where}"
                + (result.Problems.Count > 0 ? " - " + result.Problems[0] : "")
                + ". This door will not work.");
            return null;
        }

        /// <summary>
        /// The four door traits no longer do anything, and saying so is better than a
        /// field that silently stopped working.
        ///
        /// They fed DoorTuner, whose edits are discarded when the room is drafted. Kept
        /// rather than deleted so existing room definitions still load; the editor will
        /// eventually turn them into a real, UNTEMPLATED panel FSM.
        /// </summary>
        private static void WarnIgnoredDoorTraits(DoorDefinition spec, string roomId)
        {
            if (spec == null) return;

            var custom = "";
            if (!Mathf.Approximately(spec.HandleRotation, 36f))
                custom += $"handleRotation={spec.HandleRotation:F0} ";
            if (!Mathf.Approximately(spec.HandleReturnRotation, 0f))
                custom += $"handleReturnRotation={spec.HandleReturnRotation:F0} ";
            if (!Mathf.Approximately(spec.OpenVolume, 0.015f))
                custom += $"openVolume={spec.OpenVolume:F3} ";
            if (!Mathf.Approximately(spec.LockedVolume, 0.5f))
                custom += $"lockedVolume={spec.LockedVolume:F3} ";
            if (custom.Length == 0) return;

            Plugin.Logger?.LogWarning(
                $"room '{roomId}': door traits are IGNORED and have been since they were "
                + $"added ({custom.Trim()}). A templated FSM rebuilds from its template when "
                + "the room is drafted, so per-door tuning never reached play. Support for "
                + "this is planned as an authored, untemplated panel FSM - see ROADMAP, "
                + "\"Editor UI refinement\".");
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

            // The DRAFT CARD reads these, not RoomTemplate.Icon. Every stock
            // engine carries eight - NORTH/SOUTH/EAST/WEST plus a _textless
            // variant of each - and the game picks one by the room's drafted
            // orientation, which is why Corridor has 'corridor-ns' on N/S and
            // 'corridor-ew' on E/W. A room with Icon set but no Texture
            // variables draws a blank white card, which is exactly what
            // happened here before these were added.
            var icon = BundleLoader.FindTexture(def.Icon, def.SourceBundle);
            if (icon != null)
            {
                var texNames = new[]
                {
                    "NORTH", "SOUTH", "EAST", "WEST",
                    "NORTH_textless", "SOUTH_textless", "EAST_textless", "WEST_textless"
                };
                var textureVars = new Il2CppReferenceArray<FsmTexture>(texNames.Length);
                var distinct = 0;
                for (var i = 0; i < texNames.Length; i++)
                {
                    var oriented = ResolveOrientedIcon(def, texNames[i], icon);
                    if (!ReferenceEquals(oriented, icon)) distinct++;
                    var tv = new FsmTexture(texNames[i]);
                    tv.Value = oriented;
                    textureVars[i] = tv;
                }
                vars.TextureVariables = textureVars;

                Plugin.Logger?.LogInfo(
                    $"room '{def.Id}': engine card art set on {texNames.Length} texture variable(s) " +
                    $"from '{def.Icon}' ({distinct} orientation-specific, " +
                    $"{texNames.Length - distinct} falling back to it).");
            }
            else if (!string.IsNullOrWhiteSpace(def.Icon))
            {
                Plugin.Logger?.LogWarning(
                    $"room '{def.Id}': icon '{def.Icon}' did not resolve; the draft card will be blank.");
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
        private static Texture ResolveOrientedIcon(RoomDefinition def, string variable,
                                                   Texture fallback)
        {
            var name = def.Icon;
            if (string.IsNullOrWhiteSpace(name)) return fallback;

            // 'firelitcave-n' -> 'firelitcave'. Only strip a suffix that is really
            // there; an Icon named plainly ('cave') keeps its whole name as the base.
            var stem = name;
            if (stem.Length > 2 && stem[stem.Length - 2] == '-')
            {
                var last = System.Char.ToLowerInvariant(stem[stem.Length - 1]);
                if (last == 'n' || last == 'e' || last == 's' || last == 'w')
                    stem = stem.Substring(0, stem.Length - 2);
            }

            var textless = variable.EndsWith("_textless", System.StringComparison.Ordinal);
            var dir = variable.Substring(0, variable.Length - (textless ? 9 : 0));
            var suffix = dir switch
            {
                "NORTH" => "n",
                "SOUTH" => "s",
                "EAST"  => "e",
                "WEST"  => "w",
                _       => null
            };
            if (suffix == null) return fallback;

            // Textless first, then the titled card for that facing, then Icon.
            if (textless)
            {
                var t = BundleLoader.FindTexture($"{stem}-{suffix}-textless", def.SourceBundle);
                if (t != null) return t;
            }

            return BundleLoader.FindTexture($"{stem}-{suffix}", def.SourceBundle) ?? fallback;
        }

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
            var icon = BundleLoader.FindTexture(def.Icon, def.SourceBundle);
            if (icon != null)
            {
                record.Icon = icon;
                Plugin.Logger?.LogInfo($"room '{def.Id}': card icon from bundled texture '{def.Icon}'.");
            }
            else if (!string.IsNullOrWhiteSpace(def.Icon))
            {
                Plugin.Logger?.LogWarning(
                    $"room '{def.Id}': icon '{def.Icon}' is not available; the draft card will be blank.");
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

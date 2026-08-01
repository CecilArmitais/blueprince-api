using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// Side-effect-free checking of a <see cref="RoomDefinition"/> against the
    /// live scene.
    ///
    /// This is the single most valuable thing the API offers. Every failure mode
    /// in the drafting system is silent — the game logs nothing for a functional
    /// break — so without this, an author discovers a mistake by playing a full
    /// in-game day and noticing their room never appeared, or by softlocking and
    /// having to reboot. Three of the checks below correspond to failures that
    /// each cost exactly that during the investigation.
    ///
    /// Nothing here creates, registers or mutates anything.
    /// </summary>
    internal static class RoomValidator
    {
        public const int SupportedSchemaVersion = 2;

        /// <param name="def">definition to check</param>
        /// <param name="ownedPrefab">a prefab this API already created for this
        /// room, excluded from the name-collision count. Non-null only when
        /// re-validating on a scene reload, where our own surviving prefab is
        /// expected rather than a collision.</param>
        public static ValidationReport Validate(RoomDefinition def, GameObject ownedPrefab = null)
        {
            var report = new ValidationReport(def?.Id ?? "<null>");

            if (def == null)
            {
                report.Error("DEF_NULL", "definition is null.");
                return report;
            }

            // --- Document-level ------------------------------------------------
            if (def.SchemaVersion != SupportedSchemaVersion)
            {
                report.Error("SCHEMA_UNSUPPORTED",
                    $"schemaVersion {def.SchemaVersion} is not supported (this build understands {SupportedSchemaVersion}).");
            }

            if (string.IsNullOrWhiteSpace(def.Id))
                report.Error("ID_EMPTY", "id is empty. It identifies the room in logs and prevents double-registration.");

            // --- The three silent killers ---------------------------------------
            //
            // These are the checks that justify the whole type. Each corresponds
            // to a failure observed live, and none of them produce any log output
            // from the game itself.

            // RARITY is derived from BaseRarity now, so it cannot be empty or out
            // of range. The BASERARITY checks below cover both, and the old
            // RARITY_EMPTY / RARITY_UNUSUAL checks are gone because the failure
            // they guarded is no longer representable.

            if (string.IsNullOrWhiteSpace(def.RotatorTarget))
            {
                report.Error("ROTATOR_EMPTY",
                    "rotatorTarget is empty. The engine needs a RotatorTarget GameObject.",
                    "the game softlocks when a draft is opened while standing in this room. " +
                    "No exception, no log output - a reboot is the only way out.");
            }

            if (def.Pools == null || def.Pools.Count == 0)
            {
                report.Error("POOLS_EMPTY",
                    "no pools listed. A room must be in at least one picker list to be drawn.",
                    "the room is registered and legal but never offered.");
            }

            if (def.RoomCount < 1)
            {
                report.Error("ROOMCOUNT_INVALID",
                    $"roomCount is {def.RoomCount}; it must be at least 1.");
            }
            else if (def.RoomCount > 1)
            {
                report.Warn("ROOMCOUNT_BOOSTED",
                    $"roomCount is {def.RoomCount}, so this room occupies {def.RoomCount} slots " +
                    $"in each pool it joins and is {def.RoomCount}x more likely to be drawn.",
                    "fine for testing, wrong for shipping. Set it back to 1 before release.");
            }

            // --- Database record --------------------------------------------------
            if (def.BaseRarity == 0)
            {
                report.Warn("BASERARITY_ZERO",
                    "baseRarity is 0. The only stock entries at 0 are the two scene-authored " +
                    "starting rooms and a secret room, which suggests 0 means 'not draftable'.",
                    "probably never offered. Note this reading is inferred from a 3/169 " +
                    "correlation and has never been ablated.");
            }
            else if (def.BaseRarity < 1 || def.BaseRarity > 4)
            {
                report.Error("BASERARITY_RANGE",
                    $"baseRarity is {def.BaseRarity}; the draftable tiers are 1-4.");
            }

            // --- Optional Room component -------------------------------------------
            //
            // Checked before the scene-dependent block so a bad enum name is
            // reported even when validating outside a gameplay scene.
            if (def.Room != null)
                ValidateRoomComponent(report, def.Room);

            // --- Names ------------------------------------------------------------
            //
            // engineName and prefabName are DERIVED, so these report against the
            // field the author can actually fix rather than against the derived
            // value they have never seen.
            if (string.IsNullOrWhiteSpace(def.Name))
            {
                report.Error("NAME_EMPTY",
                    "name is empty. It becomes the engine object's name, and " +
                    "RoomDatabase.GetRoomByName matches on that, so the room would be " +
                    "unreachable by lookup.");
            }

            // --- Everything below needs the live scene ------------------------------
            if (!SceneRefs.TryResolve(out var refs, out var why))
            {
                report.Info("SCENE_CHECKS_SKIPPED",
                    $"scene-dependent checks were skipped: {why}.",
                    "rotator, pool and name-collision checks have NOT run. Re-validate in a " +
                    "gameplay scene before trusting this result.");
                return report;
            }

            // Name-collision gate. Two lines, and it would have caught a failure
            // that cost a full run: duplicate names make PlayMaker's by-name
            // lookups resolve to an arbitrary match.
            CheckNameFree(report, def.EngineName, "engineName", "ENGINE_NAME_TAKEN", null);
            CheckNameFree(report, def.PrefabName, "prefabName", "PREFAB_NAME_TAKEN", ownedPrefab);

            // --- Doors -------------------------------------------------------
            // Donor lookups need the live scene, so these sit here rather than
            // with the static checks above.
            if (def.Doors != null && def.Doors.Count > 0)
            {
                CheckDoorTemplates(report);

                for (var i = 0; i < def.Doors.Count; i++)
                {
                    var door = def.Doors[i];
                    if (door == null) continue;

                    var dir = (door.Direction ?? string.Empty).Trim().ToUpperInvariant();
                    if (dir != "N" && dir != "S" && dir != "E" && dir != "W")
                    {
                        report.Error("DOOR_DIRECTION_INVALID",
                            $"doors[{i}].direction is '{door.Direction}'; expected N, S, E or W.");
                        continue;
                    }

                    // Inset and offset are free authoring dimensions, so these
                    // are warnings and nothing is refused. 5 is the threshold
                    // because the room footprint is 10x10 with walls at +/-5:
                    // past that the door is not in this room any more, it is in
                    // the neighbouring one.
                    if (Mathf.Abs(door.Inset) > 5f)
                    {
                        report.Warn("DOOR_INSET_OUTSIDE",
                            $"doors[{i}].inset is {door.Inset:F3}, beyond the room's 10x10 " +
                            "footprint (walls sit at +/-5), so the door lands in the " +
                            "neighbouring room.",
                            "the door is built and works; it is simply not in this room. " +
                            "Stock values run 2.272 to 4.935, mode 4.326.");
                    }

                    if (Mathf.Abs(door.Offset) > 5f)
                    {
                        report.Warn("DOOR_OFFSET_OUTSIDE",
                            $"doors[{i}].offset is {door.Offset:F3}, which shifts the door past " +
                            "the corner of its own wall.",
                            "offset 0 centres the door, and every stock door was centred to " +
                            "within 0.02.");
                    }

                    // Handle rotation is unbounded by design - a valve wheel
                    // legitimately spins 600 degrees - but a value that large on
                    // a door the author thinks is ordinary is worth flagging.
                    if (Mathf.Abs(door.HandleRotation) > 180f)
                    {
                        report.Warn("DOOR_HANDLE_ROTATION_LARGE",
                            $"doors[{i}].handleRotation is {door.HandleRotation:F0} degrees.",
                            "stock hinged doors all use 36. The only stock value near this is " +
                            "port-door's 600, which spins a valve wheel rather than turning a knob.");
                    }

                    CheckVolume(report, i, "openVolume",   door.OpenVolume);
                    CheckVolume(report, i, "lockedVolume", door.LockedVolume);

                    // Frame and handle meshes are OPTIONAL - 33 stock doors have
                    // no frame mesh at all - so silence when unset is correct.
                    // A name that does not resolve still warns, because that is
                    // a typo rather than a choice.
                    CheckDoorMesh(report, i, "frameMesh",  door.FrameMesh,
                        "the frame will be invisible; its jamb colliders still apply",
                        def.SourceBundle);
                    CheckDoorMesh(report, i, "handleMesh", door.HandleMesh,
                        "the handle will be invisible; it is still created and still tweened " +
                        "by the door-model FSM",
                        def.SourceBundle);

                    // A named panel mesh that does not resolve is a warning, not
                    // an error: the door still works, it just falls back to the
                    // placeholder. Distinguish "still loading" from "wrong name",
                    // because they need opposite fixes.
                    if (!string.IsNullOrWhiteSpace(door.PanelMesh) &&
                        RoomBuilder.FindMeshFromBundles(door.PanelMesh, def.SourceBundle) == null)
                    {
                        if (!BundleLoader.AllDone)
                        {
                            report.Warn("DOOR_MESH_PENDING",
                                $"doors[{i}].panelMesh '{door.PanelMesh}' is not available yet - " +
                                $"{BundleLoader.PendingCount} bundle(s) still loading.",
                                "the room will be built with the placeholder slab. Load bundles " +
                                "from your plugin's Load() so they are ready before rooms register.");
                        }
                        else if (BundleLoader.HasAsset(door.PanelMesh))
                        {
                            report.Warn("DOOR_MESH_WRONG_TYPE",
                                $"doors[{i}].panelMesh '{door.PanelMesh}' exists in a bundle but is not a Mesh.");
                        }
                        else
                        {
                            report.Warn("DOOR_MESH_NOT_FOUND",
                                $"doors[{i}].panelMesh '{door.PanelMesh}' was not found in any loaded bundle.",
                                "the placeholder slab is used instead. Check the asset name matches " +
                                "the mesh's name in the bundle, not its file path.");
                        }
                    }

                    if (door.PlaceholderPanel &&
                        RoomBuilder.FindMaterial(door.PanelMaterial) == null)
                    {
                        report.Warn("DOOR_MATERIAL_NOT_FOUND",
                            $"doors[{i}].panelMaterial '{door.PanelMaterial}' does not resolve.",
                            "the placeholder panel renders with the default material, " +
                            "which is magenta under URP.");
                    }

                    // A door object on a side the Room component calls Closed is
                    // an inconsistency the game itself exhibits (9 stock rooms),
                    // so this warns rather than refuses.
                    if (def.Room != null && WallFor(def.Room, dir) != "Door")
                    {
                        report.Warn("DOOR_WALL_MISMATCH",
                            $"doors[{i}] adds a {dir} door but room.wall{DirName(dir)} is " +
                            $"'{WallFor(def.Room, dir)}'.",
                            "placement legality comes from the Room component, so the room may " +
                            "be offered where this door opens onto nothing.");
                    }
                }
            }

            // A declared door with no door object is normal (the neighbour or
            // the grid often owns the entrance), but worth surfacing for sides
            // other than south, where it usually is not intended.
            if (def.Room != null && def.Doors != null)
            {
                CheckDeclaredDoorHasObject(report, def, "N");
                CheckDeclaredDoorHasObject(report, def, "E");
                CheckDeclaredDoorHasObject(report, def, "W");
            }

            // --- rotator vs wall configuration -------------------------------
            // Measured over 102 templates, a near-strict correspondence. Getting
            // it wrong offers the room in positions it cannot legally occupy.
            if (def.Room != null && !string.IsNullOrWhiteSpace(def.RotatorTarget))
            {
                var expected = ExpectedRotator(def.Room);
                if (expected != null &&
                    !string.Equals(expected, def.RotatorTarget, System.StringComparison.OrdinalIgnoreCase))
                {
                    report.Warn("ROTATOR_MISMATCH",
                        $"walls {WallCode(def.Room)} normally use '{expected}', but rotatorTarget " +
                        $"is '{def.RotatorTarget}'.",
                        "the room may be offered where its doors open onto nothing, or be " +
                        "rotated so no door faces the corridor you drafted from.");
                }
            }

            // Rotator must actually resolve, not merely be named.
            //
            // Answered from the census rather than SceneRefs.FindSceneObject.
            // That helper tries GameObject.Find first, which is 0.5 ms when it
            // HITS — but it falls back to a full 143k-transform walk when it
            // misses, so the cost landed entirely on the failure path. Validating
            // a typo'd rotator was 218 ms slower than validating a correct one,
            // which is exactly backwards. Existence is all this check needs, and
            // the census already knows it.
            if (!string.IsNullOrWhiteSpace(def.RotatorTarget))
            {
                if (SceneRefs.CountSceneObjectsNamed(def.RotatorTarget) == 0)
                {
                    report.Error("ROTATOR_NOT_FOUND",
                        $"rotatorTarget '{def.RotatorTarget}' does not resolve to any live scene object.",
                        "same as a null rotator: silent softlock on the next draft opened from this room.");
                }
            }

            // Every named pool must exist, or the room quietly never gets drawn.
            if (def.Pools != null)
            {
                for (var i = 0; i < def.Pools.Count; i++)
                {
                    var poolName = def.Pools[i];
                    if (string.IsNullOrWhiteSpace(poolName))
                    {
                        report.Error("POOL_NAME_EMPTY", $"pools[{i}] is empty.");
                        continue;
                    }

                    var matches = SceneRefs.FindPools(poolName);
                    if (matches.Count == 0)
                    {
                        report.Error("POOL_NOT_FOUND",
                            $"pool '{poolName}' does not exist in this scene.",
                            "the room is never drawn from it. Check spelling against the live " +
                            "picker lists - names are exact, e.g. 'FRONT - Tier 1'.");
                    }
                    else
                    {
                        report.Info("POOL_OK", $"pool '{poolName}' matched {matches.Count} list(s).");
                        CheckPoolShape(report, def, poolName);
                        CheckPoolCategory(report, def, poolName);
                    }
                }
            }

            // Consistency, not correctness: worth saying, not worth refusing.
            if (def.IsDeadEnd && def.Pools != null && !def.Pools.Contains("DEADEND LIST"))
            {
                report.Warn("DEADEND_INCONSISTENT",
                    "isDeadEnd is true but 'DEADEND LIST' is not among the pools. " +
                    "The game derives dead-end status from that pool's membership, not from wall config.",
                    "the flag and the game's own view of the room disagree.");
            }

            report.Info("DB_OK", $"RoomDatabase reachable with {refs.Database.Rooms.Count} entries.");
            return report;
        }

        /// <summary>
        /// Check the optional Room component block. Enum names are validated by
        /// parsing rather than by a hardcoded list, so a game update that adds a
        /// RoomType is accepted automatically.
        /// </summary>
        private static void ValidateRoomComponent(ValidationReport report, RoomComponentDefinition room)
        {
            if (!System.Enum.TryParse<global::RoomType>(room.RoomType, true, out _))
            {
                report.Error("ROOMTYPE_UNKNOWN",
                    $"roomType '{room.RoomType}' is not a RoomType. Valid: " +
                    string.Join(", ", System.Enum.GetNames(typeof(global::RoomType))) + ".");
            }

            CheckWall(report, "wallNorth", room.WallNorth);
            CheckWall(report, "wallSouth", room.WallSouth);
            CheckWall(report, "wallEast",  room.WallEast);
            CheckWall(report, "wallWest",  room.WallWest);

            // Not an error - just never observed. All 101 stock rooms declare a
            // south door, because rooms are authored facing one way and rotated
            // into position. Deviating may well work; nobody has tried.
            if (!string.Equals(room.WallSouth, "Door", System.StringComparison.OrdinalIgnoreCase))
            {
                report.Warn("WALLSOUTH_NOT_DOOR",
                    $"wallSouth is '{room.WallSouth}'. Every one of the 101 stock rooms uses Door - " +
                    "south is the entrance side that rotation aligns to the corridor.",
                    "the room may be unenterable, or placeable only in positions nothing routes to.");
            }

            if (room.RoomSize <= 0f)
            {
                report.Error("ROOMSIZE_INVALID",
                    $"roomSize is {room.RoomSize}; it must be positive (10 on 100 of the 101 stock rooms).");
            }
            else if (System.Math.Abs(room.RoomSize - 10f) > 0.001f &&
                     System.Math.Abs(room.RoomSize - 15f) > 0.001f)
            {
                report.Warn("ROOMSIZE_UNUSUAL",
                    $"roomSize is {room.RoomSize}. The stock values are 10 (100 rooms) and 15 (Conservatory).",
                    "grid placement may not line up.");
            }
        }

        /// <summary>
        /// The three FSM templates every door is built from.
        ///
        /// Checked ONCE for the room rather than once per door, because they are
        /// no longer per-door values - they are constants, and a room with four
        /// doors reporting the same missing template four times is noise. A
        /// missing template is still an ERROR: it leaves the skeleton standing
        /// with no logic in it, which is a door-shaped object that cannot be
        /// opened, and the game logs nothing.
        /// </summary>
        private static void CheckDoorTemplates(ValidationReport report)
        {
            CheckTemplate(report, "doorFsm",       DoorDefinition.DoorFsmTemplate);
            CheckTemplate(report, "doorModel",     DoorDefinition.DoorModelTemplate);
            CheckTemplate(report, "deadEndFinder", DoorDefinition.DeadEndFinderTemplate);
        }

        private static void CheckTemplate(ValidationReport report, string what, string templateName)
        {
            if (RoomBuilder.FindFsmTemplate(templateName) != null) return;

            report.Error("DOOR_TEMPLATE_NOT_FOUND",
                $"no FsmTemplate named '{templateName}' exists ({what}).",
                "the door skeleton is built with no logic in it - a door-shaped object " +
                "that cannot be opened, with nothing logged. This is a fixed template " +
                "name, so a failure here means the game changed, not the room.");
        }

        /// <summary>
        /// A door volume. Negative is meaningless and above 1 is out of range for
        /// an AudioSource, which clamps rather than complaining.
        ///
        /// Deliberately NOT warning on "very quiet": stock open volumes are 0.015
        /// because the clips are loud and the game scales them hard, so a value
        /// that looks like a mistake is the correct one.
        /// </summary>
        private static void CheckVolume(ValidationReport report, int index, string field, float value)
        {
            if (value < 0f)
            {
                report.Error("DOOR_VOLUME_NEGATIVE",
                    $"doors[{index}].{field} is {value:F3}; volume cannot be negative.");
            }
            else if (value > 1f)
            {
                report.Warn("DOOR_VOLUME_ABOVE_ONE",
                    $"doors[{index}].{field} is {value:F3}; AudioSource clamps to 1.",
                    "the door works and sounds identical to 1.0. Stock values run " +
                    "0.015 (open) to 1.0 (locked).");
            }
        }

        /// <summary>
        /// Wall configuration as an NSEW digit string: 0=Closed 1=Door 2=Window.
        /// </summary>
        private static string WallCode(RoomComponentDefinition room)
        {
            return Digit(room.WallNorth) + Digit(room.WallSouth)
                 + Digit(room.WallEast)  + Digit(room.WallWest);
        }

        private static string Digit(string wall)
        {
            if (System.Enum.TryParse<WallType>(wall, true, out var parsed))
                return ((int)parsed).ToString();
            return "?";
        }

        /// <summary>
        /// The rotator a wall configuration normally uses. Surveyed across 102
        /// templates:
        ///   0100 (S)      -> Dead End   x28
        ///   0101 (S+W)    -> Corner     x23
        ///   0111 (S+E+W)  -> T          x13
        ///   1100 (N+S)    -> Straight   x10
        ///   1111 (all)    -> 4way       x8
        /// Exceptions are few: two 1111 rooms use T, one uses Corner, and one
        /// 1100 room uses Dead End - which is why a mismatch warns rather than
        /// errors. Returns null for configurations with no established norm.
        /// </summary>
        /// <summary>
        /// POSITIONAL pools restrict which room SHAPES may appear in them.
        ///
        /// Measured across 75 pools by resolving every member back to its
        /// engine's RotatorTarget. Each rule below is a category that is empty
        /// where the population rate says it should not be, not merely
        /// under-represented:
        ///
        ///   CORNER + The Puller  dead ends and corners ONLY. 33 memberships;
        ///                        straight/T/4-way are ~39% of rooms, so ~13
        ///                        were expected. Zero. Geometrically forced: a
        ///                        corner cell has two ADJACENT open sides.
        ///   *PIERCE*             no straights AND no 4-ways. 109 memberships,
        ///                        ~17 straights expected. Zero.
        ///   other edge/front     no 4-ways. Part of 314 memberships across all
        ///                        positional pools with ~28 expected. Zero.
        ///   CENTER               unrestricted - the only positional family
        ///                        that carries 4-ways at all.
        ///
        /// Shape is read off the ROTATOR rather than recomputed from walls,
        /// because the rotator is the canonical marker and ROTATOR_MISMATCH
        /// already checks it against the wall configuration. Deriving it twice
        /// would let the two disagree.
        ///
        /// A WARNING, never an error. It is not demonstrated that the game
        /// enforces this - the rotator governs placement directly, and these
        /// lists may express the same intent rather than implement it. What is
        /// demonstrated is that no stock room does it.
        /// </summary>
        private static void CheckPoolShape(ValidationReport report, RoomDefinition def, string poolName)
        {
            var shape = ShapeOfRotator(def.RotatorTarget);
            if (shape == null) return;                     // unknown rotator, ROTATOR_* covers it

            var p = poolName.ToUpperInvariant();
            string forbidden = null;

            if (p.StartsWith("CORNER") || p == "THE PULLER")
            {
                if (shape != "dead end" && shape != "corner")
                    forbidden = "only dead-end and corner rooms appear in corner pools (0 of 33 " +
                                "stock memberships are straight, T or 4-way)";
            }
            else if (p.Contains("PIERCE"))
            {
                if (shape == "straight" || shape == "4-way")
                    forbidden = "pierce pools carry no straight and no 4-way rooms " +
                                "(0 of 109 stock memberships)";
            }
            else if (p.StartsWith("EDGECREEP") || p.StartsWith("EDGE ADVANCE") ||
                     p.StartsWith("EDGE RETREAT") || p.StartsWith("FRONT"))
            {
                if (shape == "4-way")
                    forbidden = "no positional pool outside CENTER carries a 4-way room " +
                                "(0 of 314 stock memberships)";
            }

            if (forbidden != null)
            {
                report.Warn("POOL_SHAPE_UNSUPPORTED",
                    $"pool '{poolName}' takes a map position a {shape} room cannot occupy - {forbidden}.",
                    "the room is offered where its doors cannot all connect. Nothing in the game " +
                    "objects, so this fails silently. Use a CENTER pool for a 4-way.");
            }
        }

        /// <summary>
        /// Thematic pools are CATEGORY pools: every stock member carries the
        /// matching word in its engine's TYPE string. Verified exactly for
        /// HALLWAYS (11/11), RED ROOMS (11), OUTER ROOMS (8) and TIME ROOMS (7);
        /// the rest hold a subset of their category, consistent with PLAN PICKER
        /// being live state with drawn rooms removed.
        ///
        /// Deliberately NOT a shape check. An earlier reading of HALLWAYS LIST as
        /// a shape filter was retracted: its zero-corner composition was 0 of 11
        /// where ~2 were expected, and the pool is simply the Hallway category.
        ///
        /// CLASSROOMS and GEAR ROOMS are left out - neither maps to any observed
        /// category name, so there is nothing to check against.
        /// </summary>
        private static void CheckPoolCategory(ValidationReport report, RoomDefinition def, string poolName)
        {
            string needed = null;
            switch (poolName.ToUpperInvariant())
            {
                case "HALLWAYS LIST":    needed = "Hallway";    break;
                case "BEDROOMS LIST":    needed = "Bedroom";    break;
                case "RED ROOMS LIST":   needed = "Red Room";   break;
                case "GREEN ROOMS LIST": needed = "Green Room"; break;
                case "SHOPS LIST":       needed = "Shop";       break;
                case "OUTER ROOMS":      needed = "Outer Room"; break;
                case "TIME ROOMS":       needed = "Tomorrow";   break;
                case "BLUEPRINTS":       needed = "Blueprint";  break;
                case "BLACKPRINTS":      needed = "Blackprint"; break;
                case "DEADEND LIST":     needed = "Dead End";   break;
            }
            if (needed == null) return;

            // TOKEN match, not substring. typeText is a rich-text comma list -
            // "<color=#0093ec>Blueprint,</color><color=#6A6E7B> Dead End</color>" -
            // so it is stripped of tags and split the same way the survey read
            // the game's own TYPE strings.
            //
            // A substring match is actively wrong here, and this code shipped
            // with one. The game has TWO distinct categories that differ only by
            // quote marks: `Dead End` (37 rooms, all dead-end shaped) and
            // `"Dead End"` (3 rooms - Chamber of Mirrors, Garage, Secret
            // Passage - which are dead/straight/4-way, so the quoted form plainly
            // means something else). IndexOf("Dead End") matches both and would
            // wave through a room that is not a dead end at all.
            if (HasCategory(def.TypeText, needed)) return;

            report.Warn("POOL_CATEGORY_MISMATCH",
                $"pool '{poolName}' holds only rooms whose typeText contains '{needed}', " +
                $"but this room's typeText is '{(def.TypeText ?? "<empty>")}'.",
                "cosmetic rather than fatal - the room still draws - but it will be offered " +
                "under a heading it does not claim, and any game logic keyed on the category " +
                "will not see it.");
        }

        /// <summary>
        /// Does this rich-text type line carry <paramref name="category"/> as a
        /// whole comma-separated token?
        ///
        /// Strips every &lt;...&gt; tag, splits on commas, trims, then compares
        /// exactly. Exact comparison is the point: see the note at the call site
        /// about `Dead End` versus `"Dead End"`.
        /// </summary>
        private static bool HasCategory(string typeText, string category)
        {
            if (string.IsNullOrWhiteSpace(typeText)) return false;

            var clean = new System.Text.StringBuilder();
            var inTag = false;
            for (var i = 0; i < typeText.Length; i++)
            {
                var ch = typeText[i];
                if (ch == '<') { inTag = true; continue; }
                if (ch == '>') { inTag = false; continue; }
                if (!inTag) clean.Append(ch);
            }

            var parts = clean.ToString().Split(',');
            for (var i = 0; i < parts.Length; i++)
            {
                if (string.Equals(parts[i].Trim(), category, System.StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Door topology implied by a rotator name, or null if the name
        /// is not one of the five known rotators.</summary>
        private static string ShapeOfRotator(string rotator)
        {
            switch ((rotator ?? string.Empty).Trim().ToUpperInvariant())
            {
                case "DEAD END ROTATOR": return "dead end";
                case "STRAIGHT ROTATOR": return "straight";
                case "CORNER ROTATOR":   return "corner";
                case "T ROTATOR":        return "T";
                case "4WAY ROTATOR":     return "4-way";
            }
            return null;
        }

        /// <summary>
        /// Warn about an optional door mesh that was NAMED but does not resolve.
        /// Unset is silent - the frame and handle are genuinely optional.
        /// </summary>
        private static void CheckDoorMesh(ValidationReport report, int index,
                                          string field, string meshName, string consequence,
                                          string ownerBundle = null)
        {
            if (string.IsNullOrWhiteSpace(meshName)) return;
            if (RoomBuilder.FindMeshFromBundles(meshName, ownerBundle) != null) return;

            if (!BundleLoader.AllDone)
            {
                report.Warn("DOOR_MESH_PENDING",
                    $"doors[{index}].{field} '{meshName}' is not available yet - " +
                    $"{BundleLoader.PendingCount} bundle(s) still loading.",
                    consequence + ". Load bundles from your plugin's Load() so they are " +
                    "ready before rooms register.");
            }
            else if (BundleLoader.HasAsset(meshName))
            {
                report.Warn("DOOR_MESH_WRONG_TYPE",
                    $"doors[{index}].{field} '{meshName}' exists in a bundle but is not a Mesh.",
                    consequence + ".");
            }
            else
            {
                report.Warn("DOOR_MESH_NOT_FOUND",
                    $"doors[{index}].{field} '{meshName}' is in no loaded bundle.",
                    consequence + ".");
            }
        }

        private static string ExpectedRotator(RoomComponentDefinition room)
        {
            switch (WallCode(room))
            {
                case "0100": return "Dead End Rotator";
                case "0101": return "Corner Rotator";
                case "0111": return "T Rotator";
                case "1100": return "Straight Rotator";
                case "1111": return "4way Rotator";
            }
            return null;
        }

        private static string WallFor(RoomComponentDefinition room, string dir)
        {
            switch (dir)
            {
                case "N": return room.WallNorth;
                case "S": return room.WallSouth;
                case "E": return room.WallEast;
                case "W": return room.WallWest;
            }
            return null;
        }

        private static string DirName(string dir)
        {
            switch (dir)
            {
                case "N": return "North";
                case "S": return "South";
                case "E": return "East";
                case "W": return "West";
            }
            return dir;
        }

        /// <summary>
        /// Warn when the Room component declares a door on a side that has no
        /// door object. South is excluded by the caller: every stock room
        /// declares WallSouth=Door and 30 have no door container at all, because
        /// the entrance door is usually owned by the neighbour or the grid.
        /// </summary>
        private static void CheckDeclaredDoorHasObject(ValidationReport report, RoomDefinition def, string dir)
        {
            if (!string.Equals(WallFor(def.Room, dir), "Door", System.StringComparison.OrdinalIgnoreCase))
                return;

            for (var i = 0; i < def.Doors.Count; i++)
            {
                var d = def.Doors[i];
                if (d == null) continue;
                if (string.Equals((d.Direction ?? string.Empty).Trim(), dir, System.StringComparison.OrdinalIgnoreCase))
                    return;
            }

            report.Warn("DOOR_DECLARED_NO_OBJECT",
                $"room.wall{DirName(dir)} is 'Door' but no {dir} door object is configured.",
                "the grid will route through this side and the player will meet a solid wall, " +
                "unless the neighbouring room happens to own that door.");
        }

        private static void CheckWall(ValidationReport report, string field, string value)
        {
            if (System.Enum.TryParse<WallType>(value, true, out _)) return;

            report.Error("WALLTYPE_UNKNOWN",
                $"{field} is '{value}', which is not a WallType. Valid: " +
                string.Join(", ", System.Enum.GetNames(typeof(WallType))) + ".");
        }

        private static void CheckNameFree(ValidationReport report, string name, string field,
                                          string code, GameObject allowed)
        {
            if (string.IsNullOrWhiteSpace(name)) return;

            var count = SceneRefs.CountSceneObjectsNamed(name);

            // A prefab we created ourselves survives day transitions via
            // DontDestroyOnLoad, so on re-apply it legitimately occupies its own
            // name. That is not a collision.
            if (allowed != null && allowed.name == name && count > 0)
                count--;

            if (count > 0)
            {
                report.Error(code,
                    $"{field} '{name}' is already used by {count} live scene object(s).",
                    "PlayMaker resolves objects by name and returns an arbitrary first match, so " +
                    "draft logic has a coin-flip chance of picking the wrong one. The result is a " +
                    "silent wrong-branch stall with no log output.");
            }
        }
    }
}

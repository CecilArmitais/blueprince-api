using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using BluePrinceAPI;

namespace RoomLab
{
    /// <summary>
    /// RoomLab — BluePrinceAPI's first consumer, and its only outside-in test.
    ///
    /// Everything here is throwaway: probes and assertions.
    /// Machinery that a shipped mod would need belongs in BluePrinceAPI, not
    /// here. RoomLab has no privileged access to the API and must never be
    /// given any — if something below cannot be written without reaching into
    /// API internals, that is a finding about the API's public surface.
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency(BluePrinceAPI.PluginInfo.Guid)]
    public sealed class Plugin : BasePlugin
    {
        public const string Guid    = "com.cecilarmitais.roomlab";
        public const string Name    = "RoomLab";
        public const string Version = "0.1.0";

        private RoomDefinition _base;
        private bool _ranOnce;
        private bool _boostExported;
        private bool _boostZelda;
        private bool _boostMyRoom;
        private static int _cloneSeq;

        public override void Load()
        {
            Log.LogInfo($"{Name} {Version} loading ({Guid})");

            // --- Probe 1: is the API's public surface reachable at all? ------
            // Reading a const across an assembly boundary is inlined at compile
            // time, so this alone proves nothing at runtime. Read something the
            // API computes instead.
            var apiVersion = BluePrinceAPI.PluginInfo.Version;

            // --- Probe 2: did [BepInDependency] actually order Load()? -------
            // HardDependency is supposed to guarantee BluePrinceAPI.Load() has
            // completed before we get here. "Supposed to" is not "observed to".
            var apiReady = BluePrinceAPI.Plugin.IsLoaded;

            if (apiReady)
            {
                Log.LogInfo(
                    $"load-order probe OK: BluePrinceAPI {apiVersion} reports IsLoaded " +
                    "before RoomLab.Load() ran. [BepInDependency] ordering confirmed.");
            }
            else
            {
                Log.LogError(
                    $"load-order probe FAILED: BluePrinceAPI {apiVersion} is referenced " +
                    "and resolved, but IsLoaded is false at RoomLab.Load(). " +
                    "[BepInDependency] did NOT order initialisation. Do not trust any " +
                    "API call made during a consumer's Load() until this is understood.");
            }

            // THE `blueprince-doors` BUNDLE AND `scratch_room` ARE GONE - 2026-08-04.
            //
            // scratch_room predated the exporter: a hand-written manifest, generated
            // doors from `doors[]` entries, and a `RoomShell` prefab. The hierarchy
            // collapse deleted the generated-door path, so it had been drafting with no
            // doors at all. Its art - card icon, RoomShellMat/RoomShellTex, and the
            // DoorPanel/DoorFrame/DoorHandle meshes - now lives on example_room, which
            // is authored the way rooms are actually built.
            //
            // Removing the bundle is not just tidiness. `blueprince-doors` was built by
            // the legacy "2 - Build AssetBundles" menu item, which packs ALL of
            // Assets/BundleContent wholesale - so once example_room's dependency closure
            // pulled the same art in, two bundles provided `RoomShellMat`, `DoorPanel`
            // and friends. Global name resolution then correctly REFUSED to guess, which
            // broke scratch_room's own unqualified lookups and one validation-suite case.
            // One provider per name; deleting the duplicate provider is the fix.
            //
            // zelda_cave is unaffected: its bundle reports `Dependencies: []` and ships
            // all 24 of its own assets.

            // ACCEPTANCE TEST for the Unity exporter: a room authored entirely in
            // the editor, exported by the RoomTools package, and loaded here with
            // no hand-written manifest anywhere in the chain. Loaded INACTIVE so the
            // lifecycle test can drive it from a known state, then boosted and applied.
            var exported = Path.Combine(PluginFolder(), "bundles", "example_room");
            if (File.Exists(exported))
            {
                Log.LogInfo($"registering EXPORTER-BUILT room from '{exported}'");

                // INACTIVE, then activated below with a boost. Loading it active
                // would apply it at the packaged weight of 1 before there is any
                // chance to override, and a room already applied this scene is
                // not re-applied - so the boost would not land until tomorrow.
                RoomApi.LoadFromBundle(exported, activate: false);
                _boostExported = true;
            }
            else
            {
                Log.LogWarning($"exporter-built bundle not found at '{exported}'; skipping it.");
            }

            // THE ZELDA CAVE - a real authored room, and the first DEAD END built
            // through this pipeline. Loaded inactive then boosted below for the
            // same reason as the example room.
            //
            // Boosting matters more here than anywhere: a dead end joins
            // DEADEND LIST, which already holds 31 stock rooms, so at the
            // packaged roomCount of 1 the odds of drawing it are about 1 in 32
            // per dead-end slot. Testing at 1 would make "did the geometry work"
            // indistinguishable from "did not come up yet" for several in-game
            // days. The BUNDLE still ships at 1.
            var zelda = Path.Combine(PluginFolder(), "bundles", "zelda_cave");
            if (File.Exists(zelda))
            {
                Log.LogInfo($"registering ZELDA CAVE (dead end) from '{zelda}'");
                RoomApi.LoadFromBundle(zelda, activate: false);
                _boostZelda = true;
            }
            else
            {
                Log.LogWarning($"zelda_cave bundle not found at '{zelda}'; skipping it.");
            }

            // THE GENERATED ROOM - a room built by `Blue Prince > Create Room`, whose
            // doors, rotator and FSM wiring came from picking a shape rather than from
            // authoring anything by hand. Same three lines as the two rooms above,
            // because LoadFromBundle is the whole interface: it registers every room the
            // bundle describes and needs nothing else.
            //
            // Boosted for the same reason zelda_cave is: at the packaged roomCount of 1
            // it shares CENTER/FRONT/HALLWAYS with the stock rooms and a no-show would
            // not distinguish "the generator is broken" from "it has not come up yet".
            var mine = Path.Combine(PluginFolder(), "bundles", "my_room");
            if (File.Exists(mine))
            {
                Log.LogInfo($"registering GENERATED room from '{mine}'");
                RoomApi.LoadFromBundle(mine, activate: false);
                _boostMyRoom = true;
            }
            else
            {
                Log.LogWarning($"generated room bundle not found at '{mine}'; skipping it.");
            }

            RoomApi.DraftSystemReady += OnDraftSystemReady;

            Log.LogInfo("RoomLab ready; waiting for a scene with a draft system.");
        }

        private void OnDraftSystemReady(string sceneName)
        {
            if (_ranOnce) return;

            // The API registers bundle rooms itself now — RoomLab does not
            // discover manifests or call Add. If nothing is registered yet the
            // bundle is still loading; say so rather than reporting a failure.
            if (RoomApi.Rooms.Count == 0)
            {
                Log.LogWarning(
                    $"scene '{sceneName}': draft system ready but no rooms registered yet — " +
                    "the bundle had not finished loading. Skipping the validation suite this scene.");
                return;
            }

            _ranOnce = true;

            // The exporter-built room is the acceptance subject AND the base the suite
            // clones from, so neither can run without it.
            //
            // THIS SKIPS A SECTION, NOT THE METHOD. It used to `return`, which also
            // skipped every room below - so removing the example_room bundle silently
            // left my_room registered, inactive and in no pool, and it never appeared in
            // a draft. The log said "no rooms to apply (1 loaded, 1 inactive)" and
            // nothing else; the boost line simply never printed. One room's absence must
            // not disable another room's activation.
            var exported = RoomApi.FindById("example_room");
            if (exported == null)
            {
                Log.LogWarning("example_room (exporter-built) is not loaded; skipping the " +
                               "lifecycle test, the validation suite and its acceptance " +
                               "checks this scene. Other rooms are unaffected.");
            }
            else
            {
                _base = exported.Definition;
                RunExampleRoomChecks(exported);
            }

            // --- the Zelda cave -------------------------------------------
            var cave = RoomApi.FindById("zelda_cave");
            if (cave == null)
            {
                Log.LogWarning("zelda_cave is not loaded.");
            }
            else
            {
                if (_boostZelda)
                {
                    RoomApi.AddImmediately("zelda_cave", new RoomOverride { RoomCount = 25 });
                    _boostZelda = false;
                }

                var z = cave.Definition;
                Log.LogInfo(
                    $"ZELDA CAVE: id='{z.Id}' engine='{z.EngineName}' " +
                    $"rotator='{z.RotatorTarget}' " +
                    $"doors={(z.Doors == null ? 0 : z.Doors.Count)} (expect 0 - dead end) " +
                    $"isDeadEnd={z.IsDeadEnd} " +
                    $"walls={(z.Room == null ? "none" : z.Room.WallNorth + "/" + z.Room.WallSouth + "/" + z.Room.WallEast + "/" + z.Room.WallWest)} " +
                    $"(expect Closed/Door/Closed/Closed) " +
                    $"shell='{z.Shell}' " +
                    $"livePoolEntries={RoomApi.CountLivePoolEntries("zelda_cave")} " +
                    $"IsActive={cave.IsActive} IsLive={cave.IsLive}");
            }

            var mineHandle = RoomApi.FindById("my_room");
            if (mineHandle == null)
            {
                Log.LogWarning("my_room (Create Room generated) is not loaded; skipping it.");
            }
            else
            {
                if (_boostMyRoom)
                {
                    RoomApi.AddImmediately("my_room", new RoomOverride { RoomCount = 25 });
                    _boostMyRoom = false;
                }

                var g = mineHandle.Definition;
                Log.LogInfo(
                    $"GENERATED room: id='{g.Id}' engine='{g.EngineName}' " +
                    // NO "expect ..." annotations here. This room is rebuilt from the
                    // Create Room wizard whenever the component changes shape, so a
                    // hardcoded expectation goes stale silently and then reads as a
                    // failure - it claimed "expect T Rotator" against a corner room.
                    // The shape is whatever was authored; the exporter derives it.
                    $"rotator='{g.RotatorTarget}' " +
                    $"doors={(g.Doors == null ? 0 : g.Doors.Count)} " +
                    $"walls={(g.Room == null ? "none" : g.Room.WallNorth + "/" + g.Room.WallSouth + "/" + g.Room.WallEast + "/" + g.Room.WallWest)} " +
                    $"cards={g.CardNorth}/{g.CardSouth}/{g.CardEast}/{g.CardWest} " +
                    $"maps={g.MapNorth}/{g.MapSouth}/{g.MapEast}/{g.MapWest} " +
                    $"livePoolEntries={RoomApi.CountLivePoolEntries("my_room")} " +
                    $"IsActive={mineHandle.IsActive} IsLive={mineHandle.IsLive}");
            }

            Log.LogInfo(
                $"scene '{sceneName}': {RoomApi.Rooms.Count} room(s) registered straight from the bundle.");
            // Both of these need the base definition, which only exists when
            // example_room loaded. Guarded rather than assumed - dereferencing it
            // unguarded is what made the earlier `return` look load-bearing.
            if (_base == null) return;

            Log.LogInfo(
                $"   id='{_base.Id}' engine='{_base.EngineName}' " +
                $"doors={(_base.Doors == null ? 0 : _base.Doors.Count)} " +
                $"cardNorth='{_base.CardNorth}'");

            // The suite runs against CLONES of the registered definition, so it
            // never disturbs the live room.
            RunValidationSuite();
        }

        /// <summary>
        /// Everything that needs example_room specifically: the lifecycle test and the
        /// acceptance boost. Split out of OnDraftSystemReady so its absence skips only
        /// this, rather than every room after it.
        /// </summary>
        private void RunExampleRoomChecks(RoomHandle exported)
        {
            // LIFECYCLE FIRST, before the boost below activates the room.
            //
            // example_room is loaded with activate:false in Load(), so right here it is
            // in exactly the state the test needs: registered, inactive, in no pool. It
            // only becomes active when the boost runs a few lines down.
            //
            // An earlier version added a whole second room - a clone called
            // roomlab_probe - on the reasoning that "example_room is activated and
            // boosted, so it cannot serve". That was a misreading of WHEN, not WHETHER:
            // the test simply ran after the boost. The clone also carried geometry but
            // not FSMs, so drafting it produced a doorless twin of example_room that
            // read as the real room being broken. Ordering was the whole problem.
            RunLifecycleTest("example_room");

            {
                // BOOST FOR TESTING, via an override rather than the manifest.
                // The packaged example ships at weight 1 because that is right for
                // a real room; at weight 1 in a test it is drowned out - the
                // probe room alone carries 25 entries per list - and a no-show
                // would prove nothing. The override is exactly the mechanism for
                // this: adjust a room without editing what it shipped as.
                if (_boostExported)
                {
                    // AddImmediately, not Add: this applies it in THIS scene and
                    // lists it for later days. Add alone would defer to tomorrow.
                    RoomApi.AddImmediately("example_room", new RoomOverride { RoomCount = 25 });
                    _boostExported = false;
                    Log.LogInfo("EXPORTER-BUILT room boosted to roomCount 25 for testing " +
                                "(the bundle itself still ships at 1). Live pool entries: " +
                                RoomApi.CountLivePoolEntries("example_room"));
                }

                var d = exported.Definition;
                Log.LogInfo(
                    $"EXPORTER-BUILT room: id='{d.Id}' engine='{d.EngineName}' " +
                    $"rotator='{d.RotatorTarget}' doors={(d.Doors == null ? 0 : d.Doors.Count)} " +
                    $"room={(d.Room == null ? "none" : d.Room.WallNorth + "/" + d.Room.WallSouth + "/" + d.Room.WallEast + "/" + d.Room.WallWest)} " +
                    $"IsActive={exported.IsActive} IsLive={exported.IsLive}");
        }
        }

        /// <summary>
        /// Prove the validator speaks up.
        ///
        /// This is the highest-value test in the project. Every one of these
        /// mistakes fails SILENTLY in the game — no exception, no log line —
        /// costing either a full in-game day or a softlock and a reboot to
        /// diagnose. A validator that stays quiet on them is worthless, and the
        /// only way to know it does not is to feed it each one deliberately.
        /// </summary>
        private void RunValidationSuite()
        {
            Log.LogInfo("--- validation suite: each case SHOULD be rejected ---");

            var passed = 0;
            var total  = 0;

            // The three silent killers, first.
            total++; if (Expect("empty rotator",       d => d.RotatorTarget = "",              "ROTATOR_EMPTY"))     passed++;
            total++; if (Expect("no pools",            d => d.Pools = new List<string>(),      "POOLS_EMPTY"))       passed++;

            // Names that look plausible but resolve to nothing.
            total++; if (Expect("unknown rotator",     d => d.RotatorTarget = "No Such Rotator", "ROTATOR_NOT_FOUND")) passed++;
            total++; if (Expect("unknown pool",        d => d.Pools = new List<string> { "NO SUCH POOL" }, "POOL_NOT_FOUND")) passed++;

            // Out-of-range database record.
            total++; if (Expect("baseRarity 7",        d => d.BaseRarity = 7,                  "BASERARITY_RANGE"))  passed++;

            // The name-collision gate, against a name the game really uses.
            total++; if (Expect("engine name CLOSET",  d => d.Name = "Closet",                 "ENGINE_NAME_TAKEN")) passed++;

            // Room component: enum names are the easy thing to typo, and a
            // silently-defaulted RoomType would place the room wrongly rather
            // than fail.
            total++; if (Expect("bad roomType",        d => d.Room.RoomType  = "Hallway",      "ROOMTYPE_UNKNOWN"))  passed++;
            total++; if (Expect("bad wallType",        d => d.Room.WallEast  = "Archway",      "WALLTYPE_UNKNOWN"))  passed++;

            // Doors: a bad direction silently puts the door nowhere, and a
            // missing donor silently leaves the wall solid.
            total++; if (Expect("bad door direction",  d => d.Doors[0].Direction = "NE",       "DOOR_DIRECTION_INVALID")) passed++;
            // Door templates are fixed constants and the four tuning traits are gone,
            // so "bad template name" and "bad volume" are both unrepresentable now.
            // Direction is the only door field an author can still get wrong.

            // Pool-compatibility warnings. These do NOT invalidate a definition
            // - the game is not known to enforce them - so they need their own
            // assertion. One case per rule branch: a check that has never been
            // seen to fire is not known to work.
            total++; if (ExpectWarn("4-way in an edge pool",
                d => { d.RotatorTarget = "4way Rotator";
                       d.Pools = new List<string> { "EDGECREEP EAST" }; },
                "POOL_SHAPE_UNSUPPORTED")) passed++;
            total++; if (ExpectWarn("T in a corner pool",
                d => { d.RotatorTarget = "T Rotator";
                       d.Pools = new List<string> { "CORNER - Tier 1" }; },
                "POOL_SHAPE_UNSUPPORTED")) passed++;
            total++; if (ExpectWarn("straight in a pierce pool",
                d => { d.RotatorTarget = "Straight Rotator";
                       d.Pools = new List<string> { "EDGEPIERCE EAST" }; },
                "POOL_SHAPE_UNSUPPORTED")) passed++;
            total++; if (ExpectWarn("non-hallway in HALLWAYS LIST",
                d => { d.TypeText = "<color=#ffffff>Bedroom</color>";
                       d.Pools = new List<string> { "HALLWAYS LIST" }; },
                "POOL_CATEGORY_MISMATCH")) passed++;

            // The quote-mark trap. The game has TWO categories that differ only
            // by quoting - `Dead End` (37 rooms, all dead-end shaped) and
            // `"Dead End"` (3 rooms, none of them dead ends). A substring match
            // waves the second through, and this validator shipped with one.
            total++; if (ExpectWarn("quoted \"Dead End\" in DEADEND LIST",
                d => { d.TypeText = "<color=#6A6E7B>\"Dead End\"</color>";
                       d.Pools = new List<string> { "DEADEND LIST" }; },
                "POOL_CATEGORY_MISMATCH")) passed++;

            // ...and the unquoted form in the same pool must stay silent,
            // otherwise the case above only proves the check rejects everything.
            total++; if (ExpectNoWarn2("unquoted Dead End in DEADEND LIST",
                d => { d.TypeText = "<color=#6A6E7B>Dead End</color>";
                       d.Pools = new List<string> { "DEADEND LIST" }; },
                "POOL_CATEGORY_MISMATCH")) passed++;

            // Multi-category rooms are the common real case - Aquarium carries
            // seven - so a room listing several must match on any one of them.
            total++; if (ExpectNoWarn2("multi-category room in SHOPS LIST",
                d => { d.TypeText = "<color=#0093ec>Blueprint</color>, <color=#fff>Shop</color>";
                       d.Pools = new List<string> { "SHOPS LIST" }; },
                "POOL_CATEGORY_MISMATCH")) passed++;

            // Negative control for the same checks: a T in pools that DO carry
            // Ts, with a matching category, must stay silent. Without this the
            // four cases above are consistent with the check firing always.
            total++; if (ExpectNoWarn("T in T-legal pools", "POOL_SHAPE_UNSUPPORTED")) passed++;

            // Positive control. Without this, seven rejections prove only that
            // the validator rejects things — possibly everything.
            total++;
            var clean  = Clone(_base);
            clean.Id   = "control_valid";
            var report = RoomApi.Validate(clean);
            if (report.IsValid)
            {
                Log.LogInfo("  PASS  control: an unmodified definition validates clean.");
                passed++;
            }
            else
            {
                Log.LogError("  FAIL  control: an unmodified definition was REJECTED. " +
                             "The suite above proves nothing if the validator rejects everything.");
                report.LogTo(Log);
            }

            if (passed == total)
                Log.LogInfo($"--- validation suite: {passed}/{total} PASS ---");
            else
                Log.LogError($"--- validation suite: {passed}/{total} pass, {total - passed} FAILED ---");
        }

        /// <summary>
        /// Apply one mutation to a copy of the good definition and require the
        /// validator to produce a specific finding code.
        /// </summary>
        /// <summary>
        /// Exercise the activation lifecycle against the live scene.
        ///
        /// Every step reads back the LIVE pool count rather than trusting the
        /// call's return value. An add that silently did nothing is
        /// indistinguishable from a successful one at the call site, and that is
        /// exactly the failure this whole API exists to make loud.
        /// </summary>
        private void RunLifecycleTest(string id)
        {
            Log.LogInfo("--- lifecycle test ---");

            var h = RoomApi.FindById(id);
            Log.LogInfo($"  loaded inactive: IsActive={h.IsActive} IsLive={h.IsLive} " +
                        $"livePoolEntries={RoomApi.CountLivePoolEntries(id)}  (expect false/false/0)");

            // AddToday: does the game pick up a pool addition made mid-day, or does it
            // snapshot pools at scene start? That is the real unknown this measures.
            //
            // NO OVERRIDE. It used to pass roomCount 25 and a headline, which made
            // sense when the subject was a throwaway room; against example_room both
            // are actively wrong - the headline would leave the real room's card
            // reading as a test fixture. The assertions here measure pool COUNTS,
            // which work at any weight, so the room is added exactly as it shipped.
            var ok = RoomApi.AddToday(id);
            var after = RoomApi.CountLivePoolEntries(id);
            Log.LogInfo($"  AddToday -> {ok};  IsActive={h.IsActive} (expect false - today only) " +
                        $"IsLive={h.IsLive} livePoolEntries={after}");

            if (after == 0)
                Log.LogError("  lifecycle: AddToday reported success but the engine is in NO live pool. " +
                             "Mid-day pool addition is not taking.");
            else
                Log.LogInfo($"  lifecycle: engine is in {after} live pool slot(s). " +
                            "DRAFT NOW to confirm the game actually offers it mid-day.");

            // Idempotence: a second AddToday must not double the entries.
            RoomApi.AddToday(id);
            var again = RoomApi.CountLivePoolEntries(id);
            Log.LogInfo($"  AddToday twice -> livePoolEntries={again} (expect {after}, NOT {after * 2})");
            if (again != after)
                Log.LogError("  lifecycle: repeated AddToday changed the pool count - it is not idempotent.");

            // WITHDRAW, so the caller's boost applies to a clean slate rather than on
            // top of a today-only registration. Also the only exercise RemoveImmediately
            // gets, and the pool count returning to 0 is a real assertion.
            var removed = RoomApi.RemoveImmediately(id);
            var left    = RoomApi.CountLivePoolEntries(id);
            Log.LogInfo($"  withdrawn: RemoveImmediately -> {removed}  livePoolEntries={left} (expect 0)");
            if (left != 0)
                Log.LogError("  lifecycle: '" + id + "' is STILL in " + left + " pool slot(s) after " +
                             "RemoveImmediately.");

            // The old "NEXT DAY EXPECTATION: the room should be ABSENT" note is gone.
            // It was checkable when the subject was a throwaway room; against
            // example_room it is not, because the caller re-adds the room with
            // AddImmediately straight afterwards - which SHOULD persist. Its presence
            // tomorrow would no longer distinguish "today-only leaked" from
            // "AddImmediately worked". That behaviour is already confirmed live across
            // three in-game days; see the roadmap's registration-lifecycle entry.

            Log.LogInfo("--- lifecycle test end ---");
        }

        private bool Expect(string label, System.Action<RoomDefinition> break_, string expectedCode)
        {
            var def = Clone(_base);
            def.Id  = "broken_" + expectedCode.ToLowerInvariant();
            break_(def);

            var report = RoomApi.Validate(def);

            var found = false;
            for (var i = 0; i < report.Findings.Count; i++)
            {
                if (report.Findings[i].Code != expectedCode) continue;
                found = true;
                break;
            }

            if (found && !report.IsValid)
            {
                Log.LogInfo($"  PASS  {label}: rejected with {expectedCode}.");
                return true;
            }

            if (!found)
            {
                Log.LogError($"  FAIL  {label}: expected finding '{expectedCode}', got: {report}");
                return false;
            }

            Log.LogError($"  FAIL  {label}: produced '{expectedCode}' but the report still says valid.");
            return false;
        }

        /// <summary>
        /// Assert a WARNING code appears. Unlike <see cref="Expect"/> this does
        /// not require the report to be invalid: pool-compatibility findings are
        /// advisory, because it is measured that no stock room violates them but
        /// NOT demonstrated that the game rejects one that does.
        /// </summary>
        private bool ExpectWarn(string label, System.Action<RoomDefinition> break_, string expectedCode)
        {
            var def = Clone(_base);
            def.Id  = "warn_" + expectedCode.ToLowerInvariant();
            break_(def);

            var report = RoomApi.Validate(def);
            for (var i = 0; i < report.Findings.Count; i++)
            {
                if (report.Findings[i].Code != expectedCode) continue;
                Log.LogInfo($"  PASS  {label}: warned with {expectedCode}.");
                return true;
            }

            Log.LogError($"  FAIL  {label}: expected warning '{expectedCode}', got: {report}");
            return false;
        }

        /// <summary>Assert a code does NOT appear after a specific edit.</summary>
        private bool ExpectNoWarn2(string label, System.Action<RoomDefinition> edit, string code)
        {
            var def = Clone(_base);
            def.Id  = "nowarn2_" + code.ToLowerInvariant();
            edit(def);

            var report = RoomApi.Validate(def);
            for (var i = 0; i < report.Findings.Count; i++)
            {
                if (report.Findings[i].Code != code) continue;
                Log.LogError($"  FAIL  {label}: '{code}' fired when it should not have.");
                return false;
            }
            Log.LogInfo($"  PASS  {label}: no {code}.");
            return true;
        }

        /// <summary>Assert a code does NOT appear on the unmodified definition.</summary>
        private bool ExpectNoWarn(string label, string code)
        {
            var def = Clone(_base);
            def.Id  = "nowarn_" + code.ToLowerInvariant();

            var report = RoomApi.Validate(def);
            for (var i = 0; i < report.Findings.Count; i++)
            {
                if (report.Findings[i].Code != code) continue;
                Log.LogError($"  FAIL  {label}: '{code}' fired on a definition that should be clean.");
                return false;
            }
            Log.LogInfo($"  PASS  {label}: no {code}.");
            return true;
        }

        /// <summary>
        /// Copy with fresh collections and a fresh Room block, so mutating a
        /// clone cannot disturb the loaded definition.
        ///
        /// The Room block must be copied, not shared: the suite mutates
        /// d.Room.RoomType and d.Room.WallEast, and sharing one instance would
        /// let each broken case corrupt the real definition and every case
        /// after it — including the positive control, which would then "prove"
        /// the validator was broken.
        /// </summary>
        private static RoomDefinition Clone(RoomDefinition s)
        {
            // Unique names per clone. The suite now runs AFTER the real room is
            // registered and live, so a clone sharing its engineName/prefabName
            // trips the name-collision gate - including for the positive control,
            // which then "fails" for a reason that has nothing to do with what it
            // is testing.
            _cloneSeq++;

            return new RoomDefinition
            {
                Doors = CloneDoors(s.Doors),
                RoomCount = s.RoomCount,
                Room = s.Room == null ? null : new RoomComponentDefinition
                {
                    RoomType            = s.Room.RoomType,
                    WallNorth           = s.Room.WallNorth,
                    WallSouth           = s.Room.WallSouth,
                    WallEast            = s.Room.WallEast,
                    WallWest            = s.Room.WallWest,
                    RoomSize            = s.Room.RoomSize,
                    CornerCase          = s.Room.CornerCase,
                    RandomRotation      = s.Room.RandomRotation,
                    AlwaysOffExterior   = s.Room.AlwaysOffExterior,
                    IndirectOffExterior = s.Room.IndirectOffExterior,
                },
                SchemaVersion = s.SchemaVersion,
                Id            = s.Id + "-test" + _cloneSeq,
                Name          = s.Name + " TEST" + _cloneSeq,
                // BUILD-time fields. Omitted originally because the validation suite
                // only ever validates a clone - it never builds one - so their absence
                // could not show. It showed the moment a clone was asked to become a
                // real room: `prefab '' is not available`.
                Shell         = s.Shell,
                // The eight facings, for the same reason the build-time fields above
                // are here: a clone that quietly drops them would validate and build
                // differently from the room it claims to copy.
                CardNorth     = s.CardNorth,
                CardSouth     = s.CardSouth,
                CardEast      = s.CardEast,
                CardWest      = s.CardWest,
                MapNorth      = s.MapNorth,
                MapSouth      = s.MapSouth,
                MapEast       = s.MapEast,
                MapWest       = s.MapWest,
                ShellMaterial = s.ShellMaterial,
                RotatorTarget = s.RotatorTarget,
                BaseRarity    = s.BaseRarity,
                Pools         = new List<string>(s.Pools),
                Headline      = s.Headline,
                Description   = s.Description,
                TypeText      = s.TypeText,
                GemCost       = s.GemCost,
                IsDeadEnd     = s.IsDeadEnd,
            };
        }

        /// <summary>Deep-copy the door list for the same reason the Room block
        /// is copied: the suite mutates individual doors, and sharing instances
        /// would let one broken case corrupt every case after it.</summary>
        private static List<DoorDefinition> CloneDoors(List<DoorDefinition> src)
        {
            var copy = new List<DoorDefinition>();
            if (src == null) return copy;

            for (var i = 0; i < src.Count; i++)
            {
                var d = src[i];
                if (d == null) continue;
                copy.Add(new DoorDefinition
                {
                    Direction = d.Direction,
                    // Inset and Offset were NOT copied here while the art fields were,
                    // so every cloned door silently reverted to the 4.326 default and the
                    // DOOR_INSET_OUTSIDE / DOOR_OFFSET_OUTSIDE cases could not have been
                    // testing what they claimed. Copy the whole record.
                    Inset     = d.Inset,
                    Offset    = d.Offset,
                });
            }
            return copy;
        }

        /// <summary>
        /// Where this assembly lives. BepInEx may load a plugin from bytes, in
        /// which case Location is empty and the well-known plugin path is the
        /// only way back to our own content.
        /// </summary>
        private static string PluginFolder()
        {
            var loc = Assembly.GetExecutingAssembly().Location;
            if (!string.IsNullOrEmpty(loc))
            {
                var dir = Path.GetDirectoryName(loc);
                if (!string.IsNullOrEmpty(dir)) return dir;
            }
            return Path.Combine(Paths.PluginPath, Name);
        }
    }
}

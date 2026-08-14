using System;
using System.Collections.Generic;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// A room this API is managing. One handle per registered definition,
    /// living for the rest of the process.
    /// </summary>
    public sealed class RoomHandle
    {
        internal RoomHandle(RoomDefinition definition, GameObject prefab)
        {
            Definition = definition;
            Prefab     = prefab;
        }

        public RoomDefinition Definition { get; }

        /// <summary>The room's 3D presence. Created once, and survives day
        /// transitions because it lives under a DontDestroyOnLoad holder — not
        /// because it is itself marked so, which would not work: the call
        /// applies only to root objects.</summary>
        public GameObject Prefab { get; }

        /// <summary>The engine under The Room Engines. Destroyed and rebuilt on
        /// every scene load, so this reference changes over the room's life.</summary>
        public GameObject Engine { get; internal set; }

        /// <summary>Whether the room is currently registered in the live scene.
        /// False between a scene unload and the next successful re-apply.</summary>
        public bool IsLive { get; internal set; }

        /// <summary>How many individual picker lists the engine was added to on
        /// the most recent apply.</summary>
        public int PoolEntries { get; internal set; }

        /// <summary>
        /// Whether this room is on the AUTO-APPLY list: the set the API
        /// re-registers at the start of every day.
        ///
        /// Distinct from <see cref="IsLive"/>. IsActive is the standing
        /// intention and survives day transitions; IsLive is whether the room is
        /// registered in the scene right now. A room can be active but not live
        /// (the day has not applied yet) or live but not active (added with
        /// AddToday, so it lapses at the next day).
        /// </summary>
        public bool IsActive { get; internal set; }

        /// <summary>Patch applied over the packaged manifest at each activation.
        /// Null means ship as authored.</summary>
        public RoomOverride Override { get; internal set; }

        /// <summary>The definition actually applied - packaged, or packaged with
        /// the override patched over it.</summary>
        internal RoomDefinition Effective =>
            Override == null ? Definition : Override.ApplyTo(Definition);

        public string Id => Definition?.Id;
    }

    /// <summary>
    /// The public entry point for custom rooms.
    ///
    /// Lifecycle worth understanding before using this: a day transition
    /// reloads the scene, which destroys everything under __SYSTEM - the engine,
    /// the RoomDatabase record and all pool memberships. Only the prefab
    /// survives. So <see cref="Add"/> records an intent, and the API re-applies
    /// that intent on every scene load for the rest of the session. Callers do
    /// not need to do anything per-day.
    /// </summary>
    public static class RoomApi
    {
        private static readonly List<RoomHandle> _rooms = new List<RoomHandle>();

        // Waiting state for the post-sceneLoaded watch. See PumpWaitingScene.
        private const float PollInterval        = 0.25f;
        private const float WaitTimeoutSeconds  = 60f;
        private static bool   _waiting;
        private static string _waitingScene;
        private static float  _waitStart;
        private static float  _nextPoll;

        /// <summary>Rooms this API is managing.</summary>
        public static IReadOnlyList<RoomHandle> Rooms => _rooms;

        /// <summary>
        /// Whether the current scene has a working draft system.
        ///
        /// False on the main menu and during early load. A consumer does not
        /// need this to call <see cref="Add"/> - registration is deferred
        /// automatically - but it does need it to know whether a
        /// <see cref="Validate"/> result is complete or whether the
        /// scene-dependent checks were skipped.
        /// </summary>
        public static bool IsDraftSystemAvailable => SceneRefs.TryResolve(out _, out _);

        /// <summary>
        /// Raised after every scene load in which the draft system is available,
        /// with the scene name. This is the moment room work is safe.
        ///
        /// Exists so a consumer never has to hook SceneManager itself. That is
        /// not a convenience: subscribing to a Unity event from a mod requires
        /// constructing an Il2Cpp delegate, which drags UnityEngine and
        /// Il2Cppmscorlib into a project that otherwise needs neither. Handing
        /// consumers a plain <see cref="Action{T}"/> keeps a room mod free of
        /// interop references entirely.
        ///
        /// Raised AFTER managed rooms are re-applied, so a room added from a
        /// handler is applied immediately rather than waiting for the next load.
        /// Exceptions thrown by handlers are caught and logged - one bad
        /// consumer must not break scene handling for the others.
        /// </summary>
        public static event Action<string> DraftSystemReady;

        /// <summary>
        /// Check a definition without changing anything.
        ///
        /// Safe to call at any time. Outside a gameplay scene the checks that
        /// need live objects - rotator, pools, name collisions - cannot run, and
        /// the report says so explicitly rather than silently passing.
        /// </summary>
        public static ValidationReport Validate(RoomDefinition definition)
        {
            return RoomValidator.Validate(definition);
        }

        /// <summary>
        /// Register a room. Validation must pass, or nothing is created and null
        /// is returned with the reasons logged.
        ///
        /// Can be called before a gameplay scene exists; the room is applied on
        /// the next scene load.
        /// </summary>
        public static RoomHandle Load(RoomDefinition definition, bool activate = true)
        {
            var handle = AddCore(definition, activate);
            if (handle == null) return null;

            // Apply immediately when a gameplay scene is already up; otherwise
            // the next scene-ready pass picks it up.
            //
            // GATED ON `activate`, which it was not until 2026-08-04. `AddCore`
            // records IsActive=false, and then this applied anyway - joining pools and
            // setting IsLive - so `Load(def, activate: false)` produced a room that
            // reported inactive and was drafted regardless. Worse, Apply marks the room
            // registered-this-scene, so a later AddToday declined as a no-op.
            //
            // It hid because every caller until now loads from a bundle during
            // Plugin.Load(), BEFORE a gameplay scene exists: TryResolve fails, nothing
            // applies, and the deferred scene-ready pass does respect IsActive. The bug
            // needed a caller that loads AFTER the draft system is ready, which is only
            // reachable through the public API - so it was live, not theoretical.
            if (activate && SceneRefs.TryResolve(out var refs, out _))
                Apply(handle, refs);

            return handle;
        }

        /// <summary>
        /// Validate, build the prefab and record the room — WITHOUT applying it.
        /// Split out so a caller that is about to run its own apply pass does not
        /// apply twice, which would double every pool entry.
        /// </summary>
        private static RoomHandle AddCore(RoomDefinition definition, bool activate)
        {
            var log = Plugin.Logger;

            if (definition == null)
            {
                log?.LogError("RoomApi.Add: definition is null.");
                return null;
            }

            if (FindById(definition.Id) != null)
            {
                log?.LogError($"RoomApi.Add: a room with id '{definition.Id}' is already registered.");
                return null;
            }

            var report = Validate(definition);
            report.LogTo(log);
            if (!report.IsValid)
            {
                log?.LogError($"RoomApi.Add: refusing to register '{definition.Id}' - validation failed.");
                return null;
            }

            var prefab = RoomBuilder.CreatePrefab(definition);

            // CreatePrefab returns null when the authored prefab is missing. Since the
            // collapse there is nothing to fall back to - the prefab IS the room, not a
            // decoration inside one - so a room with no geometry must not register.
            if (prefab == null)
            {
                log?.LogError(
                    $"RoomApi.Add: refusing to register '{definition.Id}' - its prefab " +
                    "could not be built. See the error above.");
                return null;
            }

            // FSMs and ArrayList proxies, once, on the prefab the clones come from.
            //
            // Here rather than in CreatePrefab because failure has to reach THIS
            // method: a room whose rig did not install must not register at all. A
            // half-wired room looks drafted and healthy and yields nothing, which is
            // the most expensive failure in this domain and the one hardest to
            // attribute later.
            //
            // The prefab is inactive at this point, which is the documented safe
            // condition for authoring an FSM - nothing on it can start mid-build.
            if (!RoomFsmInstaller.Install(prefab, definition))
            {
                log?.LogError(
                    $"RoomApi.Add: refusing to register '{definition.Id}' - its FSM or ArrayList " +
                    "documents did not install. See the errors above.");
                if (prefab != null) UnityEngine.Object.DestroyImmediate(prefab);
                return null;
            }

            var handle = new RoomHandle(definition, prefab) { IsActive = activate };
            _rooms.Add(handle);

            log?.LogInfo($"RoomApi.Add: '{definition.Id}' registered; prefab '{definition.PrefabName}' created.");
            return handle;
        }

        /// <summary>
        /// Register every room described by a bundle. THE ONLY CALL A MOD NEEDS.
        ///
        /// The bundle is the unit of distribution: it carries the room's manifest
        /// as a TextAsset plus the meshes and textures that manifest names, so a
        /// room ships as one file with no sidecar.
        ///
        /// Returns immediately. Bundle loading is inherently multi-frame on this
        /// stack (only the async AssetBundle APIs work), so rooms are registered
        /// once the load completes — which is why this returns void rather than a
        /// handle. Watch the log, or poll <see cref="Rooms"/>.
        ///
        /// Call it from your plugin's Load(): the earlier the bundle starts, the
        /// more certainly it is ready before the first gameplay scene.
        /// </summary>
        public static void LoadFromBundle(string bundlePath, bool activate = true)
        {
            BundleLoader.Load(bundlePath);

            for (var i = 0; i < _pendingBundleSources.Count; i++)
                if (string.Equals(_pendingBundleSources[i], bundlePath, StringComparison.OrdinalIgnoreCase))
                    return;

            _pendingBundleSources.Add(bundlePath);
            _pendingBundleActivate.Add(activate);
            Plugin.Logger?.LogInfo($"queued rooms from bundle '{bundlePath}'"
                                   + (activate ? "." : " (loaded inactive - activate them yourself)."));
        }

        private static readonly List<string> _pendingBundleSources  = new List<string>();
        private static readonly List<bool>   _pendingBundleActivate = new List<bool>();

        /// <summary>
        /// Register rooms from any bundle queued by <see cref="LoadFromBundle"/>,
        /// once every bundle has finished loading.
        ///
        /// Waits for ALL bundles rather than the specific one, because a manifest
        /// in bundle A may legitimately name a mesh from bundle B, and registering
        /// early would silently fall back to placeholder geometry.
        /// </summary>
        private static void DrainPendingBundles(bool applyImmediately)
        {
            if (_pendingBundleSources.Count == 0) return;
            if (!BundleLoader.AllDone) return;

            // WAIT FOR THE GAME'S ASSETS, not just for the bundle.
            //
            // A room's prefab is built ONCE, and building it needs things that
            // belong to the game rather than to us: the door FsmTemplates and the
            // materials resolved by name. Those do not exist during 'Initialize'.
            // Registering as soon as the bundle landed produced a prefab with no
            // door FSMs and no materials - permanently, because the prefab is
            // never rebuilt. The draft system being present is the proxy for
            // "gameplay scene, game assets loaded".
            if (!SceneRefs.TryResolve(out var refs, out _)) return;

            var log = Plugin.Logger;
            // PER BUNDLE, not per batch. An earlier version collapsed the whole
            // drain to the most conservative flag, so queuing one bundle
            // inactive silently loaded every other bundle in the same batch
            // inactive too - including one explicitly asked to activate. It cost
            // an acceptance test that appeared to pass because the two rooms
            // looked alike.
            var activateByBundle = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _pendingBundleSources.Count; i++)
            {
                var name = BundleLoader.BundleNameForPath(_pendingBundleSources[i]);
                if (name == null) continue;              // failed to open; nothing to attribute
                activateByBundle[name] = _pendingBundleActivate[i];
            }

            _pendingBundleSources.Clear();
            _pendingBundleActivate.Clear();

            var defs = RoomDefinitionLoader.FromLoadedBundles();
            var added = 0;

            for (var i = 0; i < defs.Count; i++)
            {
                var def = defs[i];
                if (FindById(def.Id) != null)
                {
                    log?.LogInfo($"room '{def.Id}' is already registered; skipping the bundled copy.");
                    continue;
                }

                // A definition knows its own bundle, so it gets that bundle's
                // choice. Unattributable definitions (a loose JSON) default to
                // active, matching the single-argument Load().
                var activateThis = true;
                if (def.SourceBundle != null &&
                    activateByBundle.TryGetValue(def.SourceBundle, out var wanted))
                    activateThis = wanted;

                var handle = AddCore(def, activateThis);
                if (handle == null) continue;
                added++;

                // When draining from the pump the scene-ready pass has already
                // run, so newly added rooms must be applied here. When draining
                // from inside that pass, the caller's loop does it - applying in
                // both places would double every pool entry.
                if (applyImmediately && handle.IsActive) Apply(handle, refs);
            }

            log?.LogInfo($"bundle rooms registered: {added} of {defs.Count} manifest(s) found.");
        }

        // ==================================================================
        // ACTIVATION
        //
        // Loading a room and ACTIVATING it are separate. Loading builds the
        // bundle assets, the prefab and the handle - done once, early, and
        // permanent. A loaded-but-inactive room costs an inactive GameObject and
        // nothing else: it is in no pool and no database, so the game cannot see
        // it. That is why there is no "unload".
        //
        // Activation is the auto-apply list, maintained HERE rather than by each
        // mod. The API already re-registers every day; a mod that tracked its own
        // list would be duplicating that loop and would get the ordering wrong on
        // the day the two disagreed.
        //
        // "Today" means THIS SCENE SESSION. The boundary is a scene load, which
        // is usually a day transition but is also a save load or a return from
        // the menu.
        // ==================================================================

        /// <summary>
        /// Put a room on the auto-apply list. Takes effect at the START OF THE
        /// NEXT DAY; today is untouched.
        /// </summary>
        public static bool Add(string id, RoomOverride patch = null)
            => SetActive(id, true, patch, immediate: false, todayOnly: false);

        /// <summary>
        /// Put a room on the auto-apply list AND make it draftable right now.
        ///
        /// If today's apply has not run yet this behaves exactly like
        /// <see cref="Add"/> - the room is listed and the normal daily apply
        /// picks it up. That is what stops it registering twice, which would
        /// double its pool entries and quietly double its draw odds.
        /// </summary>
        public static bool AddImmediately(string id, RoomOverride patch = null)
            => SetActive(id, true, patch, immediate: true, todayOnly: false);

        /// <summary>Take a room off the auto-apply list. It stays draftable for
        /// the rest of today and does not come back tomorrow.</summary>
        public static bool Remove(string id)
            => SetActive(id, false, null, immediate: false, todayOnly: false);

        /// <summary>Take a room off the auto-apply list AND pull it from the
        /// live pools now, if it is currently registered.</summary>
        public static bool RemoveImmediately(string id)
            => SetActive(id, false, null, immediate: true, todayOnly: false);

        /// <summary>
        /// Make a room draftable for TODAY ONLY, without listing it. It lapses at
        /// the next scene load.
        /// </summary>
        public static bool AddToday(string id, RoomOverride patch = null)
            => SetActive(id, true, patch, immediate: true, todayOnly: true);

        /// <summary>
        /// Pull a room from the live pools for TODAY ONLY. If it is on the
        /// auto-apply list it returns tomorrow.
        /// </summary>
        public static bool RemoveToday(string id)
            => SetActive(id, false, null, immediate: true, todayOnly: true);

        /// <summary>
        /// The one implementation behind all six. Kept as a single body on
        /// purpose: the six differ only in two booleans, and six near-identical
        /// copies is how the "already applied?" check ends up subtly different in
        /// one of them.
        /// </summary>
        private static bool SetActive(string id, bool active, RoomOverride patch,
                                      bool immediate, bool todayOnly)
        {
            var log = Plugin.Logger;
            var verb = (active ? "add" : "remove") + (todayOnly ? "Today" : immediate ? "Immediately" : "");

            var handle = FindById(id);
            if (handle == null)
            {
                log?.LogError($"RoomApi.{verb}: no room with id '{id}' is loaded. " +
                              "Load its bundle before activating it.");
                return false;
            }

            if (!todayOnly)
            {
                if (handle.IsActive == active && (patch == null || handle.Override == patch))
                    log?.LogInfo($"RoomApi.{verb}: '{id}' was already {(active ? "active" : "inactive")}.");
                handle.IsActive = active;
                if (active) handle.Override = patch;
            }
            else if (active && patch != null)
            {
                // A today-only patch still has to reach the apply, so it is set
                // and then reverted below once the engine is built from it.
                handle.Override = patch;
            }

            if (!immediate)
            {
                log?.LogInfo($"RoomApi.{verb}: '{id}' takes effect at the next day."
                             + (patch == null ? "" : $" Override: {patch}."));
                return true;
            }

            // Immediate paths need the live scene.
            if (!SceneRefs.TryResolve(out var refs, out var why))
            {
                log?.LogInfo($"RoomApi.{verb}: '{id}' - no live draft system ({why}), so nothing to do now."
                             + (todayOnly ? " A today-only change outside a gameplay scene does nothing."
                                          : " The listed change still applies at the next day."));
                return !todayOnly;
            }

            if (active)
            {
                if (handle.IsLive)
                {
                    log?.LogInfo($"RoomApi.{verb}: '{id}' is already registered this scene; not re-applying.");
                    return true;
                }
                Apply(handle, refs);
                if (todayOnly && !handle.IsActive) handle.Override = null;
                return handle.IsLive;
            }

            if (!handle.IsLive)
            {
                log?.LogInfo($"RoomApi.{verb}: '{id}' is not registered this scene; nothing to pull.");
                return true;
            }

            var pulled = RoomBuilder.RemoveFromPools(handle.Effective, handle.Engine);
            handle.PoolEntries = 0;
            handle.IsLive      = false;

            // Engine and database record are LEFT STANDING. An engine in no pool
            // cannot be drawn, so this is sufficient - and destroying it while its
            // RoomTemplate is still in the database would make every
            // GetRoomByName throw, the game's own calls included.
            log?.LogInfo($"RoomApi.{verb}: '{id}' pulled from {pulled} pool entr(y/ies). "
                         + "Engine and database record left in place, deliberately.");
            return true;
        }

        /// <summary>
        /// How many picker-list slots this room's engine currently occupies,
        /// counted by walking the live lists.
        ///
        /// READ-BACK, not a stored number. PoolEntries records what we asked for;
        /// this reports what is actually there, and the two disagreeing is the
        /// whole point - an add that silently did nothing looks identical to a
        /// successful one from the caller's side.
        /// </summary>
        public static int CountLivePoolEntries(string id)
        {
            var handle = FindById(id);
            if (handle == null || handle.Engine == null) return 0;

            var def = handle.Effective;
            if (def.Pools == null) return 0;

            var total = 0;

            for (var i = 0; i < def.Pools.Count; i++)
            {
                var poolName = def.Pools[i];
                var pools = SceneRefs.FindPools(poolName);
                for (var j = 0; j < pools.Count; j++)
                    total += PoolAccess.Count(pools[j], poolName, handle.Engine);
            }
            return total;
        }

        public static RoomHandle FindById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (var i = 0; i < _rooms.Count; i++)
                if (_rooms[i].Id == id) return _rooms[i];
            return null;
        }

        /// <summary>
        /// Re-apply every managed room to the freshly loaded scene.
        /// Called by the plugin's sceneLoaded hook.
        /// </summary>
        internal static void OnSceneLoaded(string sceneName)
        {
            var log = Plugin.Logger;

            // FIRST, before anything reads the scene. Everything under __SYSTEM
            // was destroyed and rebuilt, so the previous scene's name census
            // describes objects that no longer exist - and a stale census would
            // report collisions against the dead ones while missing the live.
            SceneNameCensus.Invalidate();

            for (var i = 0; i < _rooms.Count; i++)
                _rooms[i].IsLive = false;

            if (SceneRefs.TryResolve(out var refs, out var why))
            {
                ApplyAllAndNotify(refs, sceneName, 0f);
                return;
            }

            // The draft system is not up yet. MEASURED, not assumed: on a real
            // save load the gameplay scene's sceneLoaded fires before
            // RoomDraftHelper exists, so treating this hook as "the scene is
            // ready" registers nothing at all.
            //
            // This is always logged, even with no rooms registered. An earlier
            // version gated the line behind _rooms.Count > 0, which hid the only
            // case that matters: a consumer that registers from the
            // DraftSystemReady handler has nothing registered yet, so a scene
            // where the draft system never appeared produced no output at all.
            // Silence read as success - precisely the failure shape this API
            // exists to eliminate, so it does not get to happen in the API.
            log?.LogInfo(
                $"scene '{sceneName}': draft system not available yet - {why}. " +
                $"{_rooms.Count} room(s) pending; watching for it.");

            _waitingScene = sceneName;
            _waiting      = true;
            _waitStart    = Time.realtimeSinceStartup;
            _nextPoll     = _waitStart + PollInterval;
        }

        /// <summary>
        /// Called every frame by <see cref="ScenePump"/> while waiting for the
        /// draft system to appear after a scene load. No-op the rest of the time.
        /// </summary>
        internal static void PumpWaitingScene()
        {
            // Bundles finish on their own schedule, so this has to be checked
            // every tick rather than only at scene load - a bundle that lands
            // after the draft system is ready must still get its rooms in.
            DrainPendingBundles(applyImmediately: true);

            if (!_waiting) return;

            var now = Time.realtimeSinceStartup;
            if (now < _nextPoll) return;
            _nextPoll = now + PollInterval;

            if (SceneRefs.TryResolve(out var refs, out _))
            {
                _waiting = false;
                var waited = now - _waitStart;
                Plugin.Logger?.LogInfo(
                    $"scene '{_waitingScene}': draft system appeared {waited:F2}s after sceneLoaded.");
                ApplyAllAndNotify(refs, _waitingScene, waited);
                return;
            }

            if (now - _waitStart < WaitTimeoutSeconds) return;

            // Deliberately Info, not Error. A scene with no draft system is
            // normal - the main menu never has one. Saying so plainly beats
            // crying wolf every time the player is at a menu.
            _waiting = false;
            Plugin.Logger?.LogInfo(
                $"scene '{_waitingScene}': no draft system after {WaitTimeoutSeconds:F0}s; stopped watching. " +
                "Normal for menus; unexpected in a gameplay scene.");
        }

        private static void ApplyAllAndNotify(SceneRefs refs, string sceneName, float waited)
        {
            var log = Plugin.Logger;

            // Register bundle rooms BEFORE the apply pass: the game's assets are
            // available now, and the loop below then applies old and new alike.
            DrainPendingBundles(applyImmediately: false);

            if (_rooms.Count > 0)
            {
                // A room is applied AT MOST ONCE PER SCENE. IsLive is cleared on
                // every scene load, so this both prevents a second apply and
                // guarantees a re-apply after a day transition.
                //
                // Without it, a room registered by the bundle drain gets applied
                // again by this pass, and the re-validation correctly reports
                // ENGINE_NAME_TAKEN against the engine it just created - an error
                // that looks like a name collision but is really a double apply.
                // It would also double every pool entry.
                // ONLY ACTIVE ROOMS. A loaded-but-inactive room keeps its
                // prefab and handle and is simply not registered - it is in no
                // pool and no database, so the game cannot see it. This is the
                // whole mechanism behind conditional rooms: there is nothing to
                // tear down, because a day transition wipes pools and database
                // anyway. "Not yet available" is just not applying.
                var pending = 0;
                var inactive = 0;
                for (var i = 0; i < _rooms.Count; i++)
                {
                    if (!_rooms[i].IsActive) { inactive++; continue; }
                    if (!_rooms[i].IsLive) pending++;
                }

                if (pending > 0)
                {
                    log?.LogInfo($"scene '{sceneName}': applying {pending} active room(s)"
                                 + (inactive > 0 ? $", {inactive} loaded but inactive." : "."));
                    for (var i = 0; i < _rooms.Count; i++)
                    {
                        if (!_rooms[i].IsActive || _rooms[i].IsLive) continue;
                        Apply(_rooms[i], refs);
                    }
                }
                else
                {
                    log?.LogInfo($"scene '{sceneName}': no rooms to apply "
                                 + $"({_rooms.Count} loaded, {inactive} inactive).");
                }
            }

            // GAME-WIDE, not per room, so it sits here rather than inside Apply: the
            // outer door has one fallback edge and it is retargeted once regardless of
            // how many outer rooms are registered. Same lifetime as pool membership -
            // the outer area is rebuilt daily and takes its FSM with it.
            //
            // BEFORE the handler, and unconditional. Consumers routinely register their
            // rooms FROM the DraftSystemReady handler below, so anything here that asks
            // "does a room want the outer pool yet" gets the answer no.
            PoolAccess.PatchSpawnFallback();

            // Consumers last, so a room registered from a handler is applied on
            // the spot by Add() rather than waiting a whole scene load.
            var handler = DraftSystemReady;
            if (handler == null) return;

            try
            {
                handler(sceneName);
            }
            catch (Exception ex)
            {
                log?.LogError($"a DraftSystemReady handler threw: {ex.GetType().Name} - {ex.Message}");
                log?.LogError(ex.ToString());
            }
        }

        /// <summary>
        /// Build the engine, register the database record and join the pools.
        ///
        /// Re-validates first. The check at Add time may have run outside a
        /// gameplay scene, where rotators, pools and name collisions could not
        /// be inspected - so this is the first point at which those can be
        /// trusted, and it is the last point before a mistake becomes a silent
        /// softlock.
        /// </summary>
        private static void Apply(RoomHandle handle, SceneRefs refs)
        {
            var log = Plugin.Logger;

            // EFFECTIVE, not packaged: an override patches the layers rebuilt
            // each day, and this is the moment they are rebuilt.
            var def = handle.Effective;
            if (handle.Override != null)
                log?.LogInfo($"room '{def.Id}': override active - {handle.Override}.");

            var report = RoomValidator.Validate(def, handle.Prefab, handle.Engine);
            if (!report.IsValid)
            {
                report.LogTo(log);
                log?.LogError($"room '{def.Id}': not applied - validation failed against this scene.");
                return;
            }

            var rotator = SceneRefs.FindSceneObject(def.RotatorTarget);
            if (rotator == null)
            {
                // Validation already covers this; belt and braces, because a
                // null rotator is a silent softlock rather than an exception.
                log?.LogError($"room '{def.Id}': rotator '{def.RotatorTarget}' vanished between validation and apply.");
                return;
            }

            // EXTERNAL FSMs AND PROXIES GO IN HERE, not at registration.
            //
            // A room's own prefab lives under a DontDestroyOnLoad holder and survives the
            // day, so its internal rig is installed once per process. An object OUTSIDE the
            // room has no such guarantee - most of the game, everything under `__SYSTEM`
            // included, is destroyed and rebuilt on this very scene load - so anything the
            // room installed there yesterday is already gone.
            //
            // Not fatal to the apply, deliberately. An external target that has moved or
            // vanished is a broken EFFECT, not a broken room, and refusing to register the
            // room because something elsewhere in the game changed would be the worse
            // outcome. It is an error in the log, never silent.
            if (!RoomFsmInstaller.Install(handle.Prefab, def, externalPass: true))
                log?.LogError(
                    $"room '{def.Id}': its EXTERNAL FSM or proxy did not install this scene. The " +
                    "room itself is fine and is still being registered; whatever it was meant to " +
                    "do outside itself will not happen today.");

            var engine = RoomBuilder.CreateEngine(def, handle.Prefab, rotator, refs, out var engineFsm);
            handle.Engine = engine;

            var added       = RoomBuilder.RegisterInDatabase(def, engine, engineFsm, handle.Prefab, refs);
            var poolEntries = RoomBuilder.RegisterInPools(def, engine);

            handle.PoolEntries = poolEntries;
            handle.IsLive      = true;

            var dbNote = added ? "added to RoomDatabase" : "already in RoomDatabase (deferred PopulateDatabase)";
            var roomNote = def.Room == null ? "no Room component" : $"Room component ({def.Room.RoomType})";

            // The database count is logged every apply on purpose. It cannot
            // drift today - the whole registry is rebuilt each scene load - but
            // an entry that started accumulating would silently multiply the
            // room's draw odds every day, and a number in the log is the
            // cheapest way to notice that stops being true.
            log?.LogInfo(
                $"room '{def.Id}': engine '{def.EngineName}' built, {dbNote} " +
                $"(now {refs.Database.Rooms.Count} entries), joined {poolEntries} pool list(s), {roomNote}.");

            if (poolEntries == 0)
            {
                log?.LogWarning($"room '{def.Id}': joined zero pool lists. It is registered and legal but will never be offered.");
            }

            // Read back what actually landed. Logging the intent is not the same
            // as confirming the result, and the difference is exactly what makes
            // "the room never appeared" diagnosable instead of a guess.
            RoomDiagnostics.LogAudit(def, engine, refs);
        }
    }
}

using System;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BluePrinceAPI
{
    /// <summary>
    /// BepInEx entry point. Installs a scene-load hook and a per-frame tick, and
    /// touches no game state until a room is registered.
    ///
    /// Consumers do not use this type directly — declare a dependency on
    /// <see cref="PluginInfo.Guid"/> and check <see cref="IsLoaded"/>.
    /// </summary>
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public sealed class Plugin : BasePlugin
    {
        internal static Plugin Instance { get; private set; }

        /// <summary>
        /// True once the API has finished loading.
        ///
        /// With <c>[BepInDependency]</c> on <see cref="PluginInfo.Guid"/> this is
        /// already true by the time your Load() runs; read it if you would rather
        /// verify that than assume it.
        /// </summary>
        public static bool IsLoaded { get; private set; }

        /// <summary>
        /// Log sink for the API's static machinery, which has no instance to
        /// reach <see cref="BasePlugin.Log"/> through. Internal: consumers log
        /// through their own BepInEx source so the tag identifies who spoke.
        /// </summary>
        internal static ManualLogSource Logger { get; private set; }

        /// <summary>Scene loads seen so far. A day transition reloads the scene,
        /// so this increments on every in-game day as well as at startup.</summary>
        private int _sceneLoadCount;

        /// <summary>Whether to generate authoring data for the Unity package.</summary>
        private BepInEx.Configuration.ConfigEntry<bool> _harvestCatalogue;

        public override void Load()
        {
            Instance = this;
            Logger   = Log;

            Log.LogInfo($"{PluginInfo.Name} {PluginInfo.Version} loading ({PluginInfo.Guid})");

            // Subscribe before anything else so the very first scene load is seen.
            SceneManager.add_sceneLoaded(
                (UnityEngine.Events.UnityAction<Scene, LoadSceneMode>)OnSceneLoaded);

            // Set last, and only on the success path: IsLoaded means "Load()
            // finished", not "Load() was entered". If the hook above throws,
            // consumers must see false.
            IsLoaded = true;

            // A per-frame tick is required, not a nicety: sceneLoaded fires
            // before the game's draft system exists, so the scene hook alone
            // can only ever observe "not ready".
            try
            {
                AddComponent<ScenePump>();
                Log.LogInfo("scene pump installed.");
            }
            catch (System.Exception ex)
            {
                Log.LogError(
                    $"could not install the scene pump: {ex.GetType().Name} - {ex.Message}. " +
                    "Custom rooms will only register if the draft system happens to already " +
                    "exist at sceneLoaded, which on a real save load it does not.");
            }

            // AUTHORING DATA FOR THE UNITY PACKAGE. Default ON because it costs a few
            // hundred milliseconds once per game build and nothing thereafter - the
            // run-once gate sees to that. Someone who installed this only to PLAY a room
            // mod can turn it off and lose nothing they would ever have opened.
            _harvestCatalogue = Config.Bind(
                "Authoring", "HarvestCatalogue", true,
                "Write the FSM action catalogue this install's data produces, for the Unity " +
                "Room Tools package to read. Runs once per game build, in well under a second, " +
                "and is only needed if you AUTHOR rooms. Playing rooms someone else made does " +
                "not need it.");

            if (_harvestCatalogue.Value) Catalogue.CatalogueHarvest.RunIfNeeded(Log);

            Log.LogInfo("sceneLoaded hook installed. No game state is touched until a room is registered.");
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            _sceneLoadCount++;

            // scene.name is the discriminator we care about: the gameplay scene is
            // "Mount Holly Estate", and it reloads on every day transition.
            Log.LogInfo(
                $"sceneLoaded #{_sceneLoadCount}: '{scene.name}' " +
                $"(mode={mode}, buildIndex={scene.buildIndex}, rootCount={scene.rootCount})");

            // Everything a custom room needs beyond its prefab lives under
            // __SYSTEM and is destroyed with the scene, so registration is not a
            // one-off - it has to be redone on every load, including every day
            // transition.
            RoomApi.OnSceneLoaded(scene.name);

            // Usage counts only improve the picker's sort order, so this is sampled rather
            // than measured: a menu sees a fraction of what a loaded estate does, and the
            // per-type maximum converges over sessions without either sample being wrong.
            if (_harvestCatalogue != null && _harvestCatalogue.Value)
                Catalogue.CatalogueUses.Sample(scene.name, Log);
        }
    }

    /// <summary>
    /// The plugin's per-frame tick. One instance, created once in
    /// <see cref="Plugin.Load"/>, running for the life of the process.
    ///
    /// It does two jobs, and both exist because of measured facts about this stack:
    ///
    /// 1. ADVANCE BUNDLE LOADS. Only the async AssetBundle APIs are reachable here, so
    ///    loading is unavoidably multi-frame and something has to pump it to completion.
    ///    This runs unconditionally, forever - a bundle queued on day nine still lands.
    ///
    /// 2. WAIT FOR THE DRAFT SYSTEM. On a real save load, <c>sceneLoaded</c> for the
    ///    gameplay scene fires while RoomDraftHelper still does not exist. Registering
    ///    rooms straight from the scene-load hook silently does nothing, so
    ///    <see cref="RoomApi.PumpWaitingScene"/> polls until it appears, or gives up
    ///    after a minute - a menu legitimately has no draft system.
    ///
    /// Injected into il2cpp via BasePlugin.AddComponent, which is why the IntPtr
    /// constructor is mandatory - it is the handle the runtime hands back for a managed
    /// type it now knows about. It lives beside the call that injects it: the
    /// constructor's visibility is load-bearing in a way nothing else here is, and it
    /// is easier to keep true if the two are read together.
    /// </summary>
    internal sealed class ScenePump : MonoBehaviour
    {
        /// <summary>
        /// PUBLIC ON AN INTERNAL TYPE, DELIBERATELY. Il2CppInterop finds this with
        /// <c>targetType.GetConstructor(new[] { typeof(IntPtr) })</c>
        /// (ClassInjector.cs:744, 1.5.1), which is the PUBLIC-ONLY overload - the one
        /// that does not take BindingFlags. The type's own visibility is never checked,
        /// so `internal class` is fine, but narrowing this constructor to match it would
        /// leave the injected type without its managed constructor.
        ///
        /// That failure is at RUNTIME, not at compile time. Do not "fix" the
        /// inconsistency.
        /// </summary>
        public ScenePump(IntPtr pointer) : base(pointer) { }

        private void Update()
        {
            BundleLoader.Pump();
            RoomApi.PumpWaitingScene();
        }
    }

    /// <summary>
    /// Plugin identity. Public so dependent mods can declare a load-order
    /// dependency without hardcoding the string.
    /// </summary>
    public static class PluginInfo
    {
        public const string Guid    = "com.cecilarmitais.blueprinceapi";
        public const string Name    = "BluePrinceAPI";
        public const string Version = "0.1.0";
    }
}

using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using UnityEngine.SceneManagement;

namespace BluePrinceAPI
{
    /// <summary>
    /// BepInEx entry point.
    ///
    /// Skeleton pass: this loads, reports itself, and observes scene loads.
    /// It deliberately does nothing else. Room construction lands only after a
    /// clean load is confirmed against a fresh launch.
    /// </summary>
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    public sealed class Plugin : BasePlugin
    {
        internal static Plugin Instance { get; private set; }

        /// <summary>
        /// True once <see cref="Load"/> has run to completion.
        ///
        /// Public because a dependent mod has no other way to tell. Combined
        /// with <c>[BepInDependency]</c> this should always be true by the time
        /// a consumer's Load() runs — but a consumer that wants to *verify*
        /// that, rather than assume it, needs something public to read.
        /// <see cref="Instance"/> stays internal deliberately: consumers get a
        /// readiness signal, not a handle on our internals.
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

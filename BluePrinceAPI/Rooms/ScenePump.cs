using System;
using UnityEngine;

namespace BluePrinceAPI
{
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
    /// type it now knows about.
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
}

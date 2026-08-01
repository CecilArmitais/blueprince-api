using System;
using UnityEngine;

namespace BluePrinceAPI
{
    /// <summary>
    /// A per-frame tick, used only to wait for the draft system to appear.
    ///
    /// This exists because of a measured fact: on a real save load,
    /// <c>sceneLoaded</c> for the gameplay scene fires while RoomDraftHelper
    /// still does not exist. Registering rooms straight from the scene-load hook
    /// silently does nothing. Something has to keep looking.
    ///
    /// Injected into il2cpp via BasePlugin.AddComponent, which is why the IntPtr
    /// constructor is mandatory - it is the handle the runtime hands back for a
    /// managed type it now knows about.
    /// </summary>
    public sealed class ScenePump : MonoBehaviour
    {
        public ScenePump(IntPtr pointer) : base(pointer) { }

        private void Update()
        {
            // Bundle loading is necessarily multi-frame: the synchronous
            // AssetBundle APIs are unreachable on this stack, so only the async
            // ones can be used and they need pumping to completion.
            BundleLoader.Pump();

            RoomApi.PumpWaitingScene();
        }
    }
}

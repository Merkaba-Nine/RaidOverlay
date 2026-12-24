using System;
using UnityEngine;

namespace RaidOverlay
{
    /// <summary>
    /// The only piece the game itself sees: Unity calls it every frame and it passes that on to the plugin.
    /// Everything else stays in plain .NET, where it is faster.
    /// </summary>
    public class OverlayRunner : MonoBehaviour
    {
        internal static RaidOverlayPlugin Plugin;
        private bool _started;

        public OverlayRunner(IntPtr pointer) : base(pointer) { }

        public void Update()
        {
            if (Plugin == null) return;
            if (!_started)
            {
                _started = true;
                Plugin.Begin(transform);
                return;
            }
            Plugin.Update();
        }

        public void OnDestroy() => Plugin?.Shutdown();
    }
}

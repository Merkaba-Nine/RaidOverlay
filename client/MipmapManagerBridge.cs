using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace RaidOverlay
{
    /// <summary>
    /// When Mipmap Manager is installed too, quiets its overlay, F9 keys and raid summary so nothing shows twice.
    /// This only swaps settings in memory. Mipmap Manager's own config file is never touched, so removing this mod
    /// brings its overlay straight back. Its texture budget features keep running as normal.
    /// </summary>
    internal sealed class MipmapManagerBridge
    {
        public const string Guid = "com.merkabanine.mipmapmanager";
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private readonly ManualLogSource _log;
        private object _plugin;
        private Swap _show, _toggle, _compact, _summary;

        public bool IsInstalled { get; private set; }

        private sealed class Swap
        {
            public FieldInfo Field;
            public object Original;
            public object Quiet;
        }

        public MipmapManagerBridge(ManualLogSource log)
        {
            _log = log;
        }

        /// <summary>Call after every plugin has loaded.</summary>
        public void Connect()
        {
            if (!Chainloader.PluginInfos.TryGetValue(Guid, out PluginInfo info) || info.Instance == null) return;
            IsInstalled = true;
            _plugin = info.Instance;
            try
            {
                // Settings that exist only in memory: saving is off, and the file is never created.
                var quiet = new ConfigFile(Path.Combine(Paths.CachePath, "RaidOverlay.memory-only.cfg"), false) { SaveOnConfigSet = false };
                _show = Prepare("_showOverlay", quiet.Bind("Quiet", "Show", false));
                _toggle = Prepare("_toggleOverlayHotkey", quiet.Bind("Quiet", "Toggle", KeyboardShortcut.Empty));
                _compact = Prepare("_compactHotkey", quiet.Bind("Quiet", "Compact", KeyboardShortcut.Empty));
                _summary = Prepare("_raidSummary", quiet.Bind("Quiet", "Summary", false));
            }
            catch (Exception ex)
            {
                _log.LogWarning("Could not hide Mipmap Manager's overlay: " + ex.Message);
            }
        }

        public void Apply(bool replaceOverlay, bool replaceSummary)
        {
            if (_plugin == null) return;
            try
            {
                Set(_show, replaceOverlay);
                Set(_toggle, replaceOverlay);
                Set(_compact, replaceOverlay);
                Set(_summary, replaceSummary);

                object overlay = _plugin.GetType().GetField("_overlay", Any)?.GetValue(_plugin);
                bool show = _show?.Field.GetValue(_plugin) is ConfigEntry<bool> entry && entry.Value;
                if (_show != null)
                    overlay?.GetType().GetMethod("SetVisible", Any)?.Invoke(overlay, new object[] { show, true });
            }
            catch (Exception ex)
            {
                _log.LogWarning("Could not hide Mipmap Manager's overlay: " + (ex.InnerException ?? ex).Message);
            }
        }

        private Swap Prepare(string field, object quiet)
        {
            FieldInfo f = _plugin.GetType().GetField(field, Any);
            // Older or newer versions may differ; leave anything unexpected alone.
            if (f == null || !f.FieldType.IsInstanceOfType(quiet)) return null;
            return new Swap { Field = f, Original = f.GetValue(_plugin), Quiet = quiet };
        }

        private void Set(Swap swap, bool quiet)
        {
            swap?.Field.SetValue(_plugin, quiet ? swap.Quiet : swap.Original);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;

namespace RaidOverlay.ModCost
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency("com.sptushonka.core", BepInDependency.DependencyFlags.SoftDependency)]
    public class ModCostPlugin : BasePlugin
    {
        public const string Guid = "com.merkabanine.raidoverlay.modcost";
        public const string Name = "Raid Overlay Mod Cost";
        public const string Version = "1.2.0";

        // Mods whose own name is too long for the panel.
        private static readonly Dictionary<string, string> ShortNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "com.acidphantasm.botplacementsystem", "ABPS" },
        };

        public override void Load()
        {
            ModCostRunner.Recorder = new Recorder(typeof(Il2CppObjectBase), ListMods, m => Log.LogInfo(m), m => Log.LogWarning(m));
            AddComponent<ModCostRunner>();
        }

        private static List<(string, string, Assembly, string)> ListMods()
        {
            var list = new List<(string, string, Assembly, string)>();
            foreach (PluginInfo p in IL2CPPChainloader.Instance.Plugins.Values)
            {
                // SPT's own parts are left alone.
                if (p.Instance == null || p.Metadata.GUID == Guid || p.Metadata.GUID.StartsWith("com.sptushonka.", StringComparison.OrdinalIgnoreCase)) continue;
                string folder = Path.GetDirectoryName(p.Location);
                if (string.Equals(folder?.TrimEnd('\\', '/'), BepInEx.Paths.PluginPath.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) folder = null;
                list.Add((p.Metadata.GUID, ShortNames.TryGetValue(p.Metadata.GUID, out string s) ? s : p.Metadata.Name, p.Instance.GetType().Assembly, folder));
            }
            return list;
        }
    }

    /// <summary>The only piece the game sees. Unity calls it every frame.</summary>
    public class ModCostRunner : MonoBehaviour
    {
        internal static Recorder Recorder;

        public ModCostRunner(IntPtr pointer) : base(pointer) { }

        public void Update() => Recorder?.Tick();
    }
}

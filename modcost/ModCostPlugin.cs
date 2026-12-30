using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using UnityEngine;

namespace RaidOverlay.ModCost
{
    [BepInPlugin(Guid, Name, Version)]
    public class ModCostPlugin : BaseUnityPlugin
    {
        public const string Guid = "com.merkabanine.raidoverlay.modcost";
        public const string Name = "Raid Overlay Mod Cost";
        public const string Version = "1.2.0";

        // Mods whose own name is too long for the panel.
        private static readonly Dictionary<string, string> ShortNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "com.acidphantasm.botplacementsystem", "ABPS" },
        };

        private Recorder _recorder;

        private void Awake()
        {
            _recorder = new Recorder(typeof(MonoBehaviour), ListMods, m => Logger.LogInfo(m), m => Logger.LogWarning(m));
        }

        private void Update() => _recorder?.Tick();

        private static List<(string, string, Assembly, string)> ListMods()
        {
            var list = new List<(string, string, Assembly, string)>();
            foreach (PluginInfo p in Chainloader.PluginInfos.Values)
            {
                // SPT's own parts are left out. Cast to object: a plugin whose game object is gone still has its code.
                string guid = p.Metadata.GUID;
                if ((object)p.Instance == null || guid == Guid || guid.StartsWith("com.spt.", StringComparison.OrdinalIgnoreCase) ||
                    guid.StartsWith("com.sptushonka.", StringComparison.OrdinalIgnoreCase)) continue;
                string folder = Path.GetDirectoryName(p.Location);
                if (string.Equals(folder?.TrimEnd('\\', '/'), Paths.PluginPath.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) folder = null;
                list.Add((guid, ShortNames.TryGetValue(guid, out string s) ? s : p.Metadata.Name, p.Instance.GetType().Assembly, folder));
            }
            return list;
        }
    }
}

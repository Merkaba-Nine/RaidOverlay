using System;
using BepInEx.Configuration;

namespace RaidOverlay
{
    /// <summary>
    /// Read by the BepInEx ConfigurationManager (F12 menu) by name. Only the fields used here are declared.
    /// </summary>
#pragma warning disable 0169, 0414, 0649
    internal sealed class ConfigurationManagerAttributes
    {
        public bool? ShowRangeAsPercent;
        public Action<ConfigEntryBase> CustomDrawer;
        public bool? Browsable;
        public string Category;
        public object DefaultValue;
        public bool? HideDefaultButton;
        public bool? HideSettingName;
        public string Description;
        public string DispName;
        public int? Order;
        public bool? ReadOnly;
        public bool? IsAdvanced;
    }
#pragma warning restore 0169, 0414, 0649
}

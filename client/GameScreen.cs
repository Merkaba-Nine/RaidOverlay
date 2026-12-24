using System;
using System.Collections.Generic;
using System.Reflection;

namespace RaidOverlay
{
    internal enum Zone { Unknown, Menu, Loading, Playing }

    /// <summary>
    /// Asks Tarkov which of its screens is open. Everything is looked up by name, so if a game update
    /// moves things, this reports Unknown and the overlay works as if the screen settings were off.
    /// </summary>
    internal sealed class GameScreen
    {
        // Screens that can open anywhere, such as the inventory and settings, are left out: they don't change the zone.
        // So are those from before the main menu, which keeps the zone Unknown until the player gets there.
        private static readonly string[] MenuScreens =
        {
            "MainMenu", "Traders", "Trader", "FleaMarket",
            "SelectRaidSide", "SelectLocation", "KeyAccess", "MapPoints", "MatchMakerAccept", "Insurance", "OfflineRaid",
            "ScavInventory", "ExitStatus", "KillList", "SessionStatistics", "SessionExperience", "HealthTreatment"
        };
        private static readonly string[] LoadingScreens = { "TimeHasCome" };
        private static readonly string[] PlayingScreens =
        {
            "BattleUI", "FinalCountdown", "Hideout", "HideoutAreaItemsTransfer", "HideoutAreaMannequinEquipment", "HideoutCircleOfCultists"
        };

        private readonly Dictionary<int, Zone> _zones = new Dictionary<int, Zone>();
        private Func<object> _currentScreen;
        private Func<Enum> _currentType;
        private int _inventory = -1, _last = -1;

        /// <summary>Where the player is, going by the last screen that tells.</summary>
        public Zone Zone { get; private set; }
        public bool IsConnected => _currentScreen != null;
        public bool InventoryOpen { get; private set; }

        /// <summary>Returns null when it worked, otherwise what was missing.</summary>
        public string Connect()
        {
            try
            {
                Type types = GameTypes.Find("EFT.UI.Screens.EEftScreenType");
                Type manager = GameTypes.Find("EFT.UI.Screens.EftScreenManager");
                Type general = GameTypes.Find("EFT.UI.Screens.IScreenManager");
                object instance = manager?.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
                MethodInfo screen = manager?.GetProperty("CurrentScreenController", BindingFlags.Instance | BindingFlags.Public)?.GetGetMethod();
                MethodInfo type = general?.GetProperty("CurrentScreenType")?.GetGetMethod();
                if (types == null || instance == null || screen == null || type == null) return "screen manager not found";

                Add(types, MenuScreens, Zone.Menu);
                Add(types, LoadingScreens, Zone.Loading);
                Add(types, PlayingScreens, Zone.Playing);
                if (Enum.IsDefined(types, "Inventory")) _inventory = Convert.ToInt32(Enum.Parse(types, "Inventory"));

                var currentType = (Func<Enum>)Delegate.CreateDelegate(typeof(Func<Enum>), instance, type);
                _currentScreen = (Func<object>)Delegate.CreateDelegate(typeof(Func<object>), instance, screen);
                _currentType = currentType;
                return null;
            }
            catch (Exception ex)
            {
                _currentScreen = null;
                return (ex.InnerException ?? ex).Message;
            }
        }

        private void Add(Type types, string[] names, Zone zone)
        {
            foreach (string name in names)
                if (Enum.IsDefined(types, name)) _zones[Convert.ToInt32(Enum.Parse(types, name))] = zone;
        }

        /// <summary>Returns true if another screen has opened since the last call.</summary>
        public bool Poll()
        {
            if (_currentScreen == null) return false;
            // Between two screens there is none, and asking for its type would throw.
            int now = _currentScreen() == null ? -1 : Convert.ToInt32(_currentType());
            if (now == _last) return false;
            _last = now;
            InventoryOpen = now >= 0 && now == _inventory;
            if (_zones.TryGetValue(now, out Zone zone)) Zone = zone;
            return true;
        }
    }
}

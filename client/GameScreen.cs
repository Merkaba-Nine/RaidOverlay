using System;
using EFT.UI.Screens;

namespace RaidOverlay
{
    internal enum Zone { Unknown, Menu, Loading, Playing }

    /// <summary>
    /// Asks Tarkov which of its screens is open. If that ever fails, it stops asking and
    /// the overlay works as if the screen settings were off.
    /// </summary>
    internal sealed class GameScreen
    {
        private EftScreenManager _manager;
        private int _last = -1;

        /// <summary>Where the player is, going by the last screen that tells.</summary>
        public Zone Zone { get; private set; }
        public bool IsConnected => _manager != null;
        public bool InventoryOpen { get; private set; }

        /// <summary>Returns null when it worked, otherwise what was missing.</summary>
        public string Connect()
        {
            try
            {
                _manager = EftScreenManager.Instance;
                if (_manager == null) return "screen manager not found";
                CurrentScreen();
                return null;
            }
            catch (Exception ex)
            {
                _manager = null;
                return ex.Message;
            }
        }

        private int CurrentScreen()
        {
            // Between two screens there is none.
            var screen = _manager.CurrentScreenController;
            return screen == null ? -1 : (int)screen.ScreenType;
        }

        /// <summary>Returns true if another screen has opened since the last call.</summary>
        public bool Poll()
        {
            if (_manager == null) return false;
            int now;
            try
            {
                now = CurrentScreen();
            }
            catch
            {
                _manager = null;
                Zone = Zone.Unknown;
                InventoryOpen = false;
                throw;
            }
            if (now == _last) return false;
            _last = now;
            InventoryOpen = now == (int)EEftScreenType.Inventory;
            Zone zone = ZoneOf((EEftScreenType)now);
            if (zone != Zone.Unknown) Zone = zone;
            return true;
        }

        // Screens that can open anywhere, such as the inventory and settings, are left out: they don't change the zone.
        // So are those from before the main menu, which keeps the zone Unknown until the player gets there.
        internal static Zone ZoneOf(EEftScreenType screen)
        {
            switch (screen)
            {
                case EEftScreenType.MainMenu:
                case EEftScreenType.Traders:
                case EEftScreenType.Trader:
                case EEftScreenType.FleaMarket:
                case EEftScreenType.SelectRaidSide:
                case EEftScreenType.SelectLocation:
                case EEftScreenType.KeyAccess:
                case EEftScreenType.MapPoints:
                case EEftScreenType.MatchMakerAccept:
                case EEftScreenType.Insurance:
                case EEftScreenType.OfflineRaid:
                case EEftScreenType.ScavInventory:
                case EEftScreenType.ExitStatus:
                case EEftScreenType.KillList:
                case EEftScreenType.SessionStatistics:
                case EEftScreenType.SessionExperience:
                case EEftScreenType.HealthTreatment:
                case EEftScreenType.NewsHub:
                case EEftScreenType.Seasons:
                    return Zone.Menu;
                case EEftScreenType.TimeHasCome:
                    return Zone.Loading;
                case EEftScreenType.BattleUI:
                case EEftScreenType.FinalCountdown:
                case EEftScreenType.Hideout:
                case EEftScreenType.HideoutAreaItemsTransfer:
                case EEftScreenType.HideoutAreaMannequinEquipment:
                case EEftScreenType.HideoutCircleOfCultists:
                    return Zone.Playing;
                default:
                    return Zone.Unknown;
            }
        }
    }
}

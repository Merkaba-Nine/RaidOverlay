using System;
using Comfort.Common;
using EFT.UI;
using UnityEngine;

namespace RaidOverlay
{
    /// <summary>Plays one of Tarkov's own UI sounds (EUISoundType) through the game's GUISounds player.</summary>
    internal static class UiSounds
    {
        public static readonly string[] Names =
        {
            "MenuInspectorWindowOpen", "MenuInspectorWindowClose", "MenuContextMenu", "MenuDropdown", "MenuDropdownSelect",
            "MenuCheckBox", "MenuEscape", "MenuModdingOpen", "MenuModdingClose", "MenuOpenContainer", "MenuMapTag",
            "ButtonClick", "ButtonOver", "ButtonBottomBarClick", "DialogButtonClick", "DialogButtonHover",
            "BackpackOpen", "BackpackClose", "ChatSelect", "ErrorMessage", "QuestStarted", "QuestCompleted",
            "QuestSubTrackComplete", "AchievementCompleted", "RepairComplete", "TradeOperationComplete",
            "GeneratorTurnOn", "GeneratorTurnOff"
        };

        private static GUISounds _player;
        private static bool _loggedFailure, _loggedSuccess;
        public static BepInEx.Logging.ManualLogSource Log;

        public static void Play(string soundName)
        {
            if (string.IsNullOrEmpty(soundName)) return;
            try
            {
                GUISounds player = FindPlayer();
                if (player == null)
                {
                    Fail("Tarkov's UI sound player is not loaded yet");
                    return;
                }

                player.PlayUISound(Enum.Parse<EUISoundType>(soundName, true));
                if (!_loggedSuccess && Log != null)
                {
                    _loggedSuccess = true;
                    Log.LogInfo("Overlay sounds working (" + soundName + ").");
                }
            }
            catch (Exception ex)
            {
                // A missing sound must never break the overlay.
                Fail(ex.Message);
            }
        }

        private static GUISounds FindPlayer()
        {
            if (_player != null) return _player;
            if (Singleton<GUISounds>.Instantiated) _player = Singleton<GUISounds>.Instance;
            if (_player != null) return _player;

            // Not registered yet: find the live instance in the scene.
            foreach (GUISounds sounds in Resources.FindObjectsOfTypeAll<GUISounds>())
                if (sounds != null && sounds.gameObject.scene.IsValid()) return _player = sounds;
            return null;
        }

        private static void Fail(string why)
        {
            if (_loggedFailure || Log == null) return;
            _loggedFailure = true;
            Log.LogWarning("Overlay sound skipped: " + why);
        }
    }
}

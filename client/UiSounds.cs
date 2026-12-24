using System;
using System.Reflection;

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

        private static bool _resolved;
        private static Type _enumType;
        private static PropertyInfo _instanceProp;
        private static PropertyInfo _instantiatedProp;
        private static MethodInfo _play;

        private static UnityEngine.Object _cachedPlayer;
        private static bool _loggedFailure;
        private static bool _loggedSuccess;
        public static BepInEx.Logging.ManualLogSource Log;

        public static void Play(string soundName)
        {
            if (string.IsNullOrEmpty(soundName)) return;
            try
            {
                Resolve();
                if (_play == null || _enumType == null)
                {
                    Fail("Tarkov's UI sound player was not found");
                    return;
                }

                object player = FindPlayer();
                if (player == null)
                {
                    Fail("Tarkov's UI sound player is not loaded yet");
                    return;
                }

                object sound = Enum.Parse(_enumType, soundName, true);
                _play.Invoke(player, new[] { sound });
                if (!_loggedSuccess && Log != null)
                {
                    _loggedSuccess = true;
                    Log.LogInfo("Overlay sounds working (" + soundName + ").");
                }
            }
            catch (Exception ex)
            {
                // A missing sound must never break the overlay.
                Fail((ex.InnerException ?? ex).Message);
            }
        }

        private static object FindPlayer()
        {
            if (_cachedPlayer != null) return _cachedPlayer;

            try
            {
                if (_instanceProp != null && (_instantiatedProp == null || (bool)_instantiatedProp.GetValue(null)))
                {
                    if (_instanceProp.GetValue(null) is UnityEngine.Object o && o != null) return _cachedPlayer = o;
                }
            }
            catch { }

            // Not registered as a singleton in this build: find the live instance in the scene.
            Type sounds = GameTypes.Find("EFT.UI.GUISounds");
            if (sounds == null) return null;
            foreach (var o in UnityEngine.Resources.FindObjectsOfTypeAll(sounds))
            {
                if (o is UnityEngine.Component c && c != null && c.gameObject.scene.IsValid())
                    return _cachedPlayer = o;
            }
            return null;
        }

        private static void Fail(string why)
        {
            if (_loggedFailure || Log == null) return;
            _loggedFailure = true;
            Log.LogWarning("Overlay sound skipped: " + why);
        }

        private static void Resolve()
        {
            if (_resolved) return;
            Type sounds = GameTypes.Find("EFT.UI.GUISounds");
            if (sounds == null) return;
            _resolved = true;

            // Take the sound enum straight from the method, so we always use the game's own type.
            foreach (var m in sounds.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            {
                if (m.Name != "PlayUISound") continue;
                var ps = m.GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType.IsEnum)
                {
                    _play = m;
                    _enumType = ps[0].ParameterType;
                    break;
                }
            }

            Type closed = GameTypes.Singleton(sounds);
            if (closed != null)
            {
                _instanceProp = closed.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public);
                _instantiatedProp = closed.GetProperty("Instantiated", BindingFlags.Static | BindingFlags.Public);
            }
        }
    }
}

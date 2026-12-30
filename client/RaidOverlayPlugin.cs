using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace RaidOverlay
{
    internal enum MenuMode { Normal, SlowerUpdates, Disabled }

    internal enum Place { Raid, Menu, RaidLoading, Hideout, Trader }

    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency(MipmapManagerBridge.Guid, BepInDependency.DependencyFlags.SoftDependency)]
    public class RaidOverlayPlugin : BaseUnityPlugin
    {
        public const string Guid = "com.merkabanine.raidoverlay";
        public const string Name = "Raid Overlay";
        public const string Version = "1.2.0";

        // Map location ids as used by Tarkov, with friendly names for the raid summary.
        private static readonly Dictionary<string, string> Maps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "bigmap", "Customs" }, { "factory4_day", "Factory (Day)" }, { "factory4_night", "Factory (Night)" },
            { "Interchange", "Interchange" }, { "laboratory", "The Lab" }, { "Lighthouse", "Lighthouse" },
            { "RezervBase", "Reserve" }, { "Sandbox", "Ground Zero" }, { "Sandbox_high", "Ground Zero (21+)" },
            { "Shoreline", "Shoreline" }, { "TarkovStreets", "Streets of Tarkov" }, { "Woods", "Woods" }, { "hideout", "Hideout" },
        };

        private static readonly string[] IconNames =
            { "Default", "Alert", "Note", "Quest", "Achievement", "EntryPoint", "Hideout", "Mail", "Friend", "RagFair" };

        // 1. Overlay
        private ConfigEntry<bool> _showOverlay;
        private ConfigEntry<KeyboardShortcut> _toggleHotkey;
        private ConfigEntry<KeyboardShortcut> _slimHotkey;
        private ConfigEntry<bool> _slimMode;
        private ConfigEntry<KeyboardShortcut> _largeHotkey;
        private ConfigEntry<KeyboardShortcut> _modCostHotkey;
        private ConfigEntry<bool> _largeMode;
        private ConfigEntry<LargeLayout> _largeLayout;
        private ConfigEntry<MenuMode> _menuMode;
        private ConfigEntry<MenuMode> _hideoutMode;
        private ConfigEntry<MenuMode> _traderMode;
        private ConfigEntry<bool> _hideInInventory;
        private ConfigEntry<bool> _keepMeasuring;
        private ConfigEntry<ScreenCorner> _corner;
        private ConfigEntry<int> _x;
        private ConfigEntry<int> _y;
        private ConfigEntry<float> _scale;

        // 2. Rows
        private ConfigEntry<bool> _cpuBar;
        private ConfigEntry<bool> _gpuBar;
        private ConfigEntry<bool> _ramBar;
        private ConfigEntry<bool> _graphRow;
        private ConfigEntry<bool> _vramRow;
        private ConfigEntry<bool> _limitTag;
        private ConfigEntry<int> _graphSeconds;
        private ConfigEntry<bool> _driveLine;

        // 3. Icon and alerts
        private ConfigEntry<string> _icon;
        private ConfigEntry<bool> _alertIcon;
        private ConfigEntry<int> _alertFreeVramMB;
        private ConfigEntry<int> _alertRamPercent;

        // 4. Sounds
        private ConfigEntry<bool> _sounds;
        private ConfigEntry<string> _openSound;
        private ConfigEntry<string> _closeSound;

        // 5. Raid Summary
        private ConfigEntry<bool> _raidSummary;

        // 6. Mipmap Manager
        private ConfigEntry<bool> _replaceMipmapManager;
        private ConfigEntry<bool> _mipBudgetRow;

        // Runtime
        private const float SampleInterval = 0.5f;
        private SystemMonitor _monitor;
        private readonly FrameStats _frames = new FrameStats();
        private readonly LimitDetector _limits = new LimitDetector();
        private FrameGraph _graph;
        private ToastOverlay _overlay;
        // Both layouts are built once, so switching between them in a raid costs next to nothing.
        private LargeView _side, _top;
        private readonly ModCostFeed _modCosts = new ModCostFeed();
        private bool _modCost;           // its hotkey has opened the side column with the mod cost panel
        private bool _modCostShowed, _modCostWoke; // what the overlay has to go back to afterwards
        private float _modCostTimer;
        private LargeView _large => CurrentLayout == LargeLayout.SideColumn ? _side : _top;
        private readonly LargeViewData _data = new LargeViewData();
        private readonly History _avgHistory = new History(LargeView.FpsSamples);
        private readonly History _slowHistory = new History(LargeView.FpsSamples);
        private readonly History _cpuHistory = new History(LargeView.UsageSamples);
        private readonly History _gpuHistory = new History(LargeView.UsageSamples);
        private readonly History _driveReads = new History(LargeView.UsageSamples);
        private readonly History _driveWrites = new History(LargeView.UsageSamples);
        private MipmapManagerBridge _mipmapManager;
        private float _sampleTimer, _slowTimer, _styleTimer, _styleSearchElapsed;
        private bool _styleIssueLogged, _monitorLogged;
        private int _rebuilds, _lastSampleId;
        private float _nextErrorLog;

        // Raid tracking (all via reflection so the plugin survives game updates)
        private PropertyInfo _singletonInstantiated;
        private PropertyInfo _singletonInstance;
        private PropertyInfo _locationIdProp;
        private FieldInfo _mainPlayerField;
        private bool _inRaid, _raidCounting;
        private bool _visiting;          // seeing a trader in person
        private readonly GameScreen _screen = new GameScreen();
        private float _screenTimer;
        private Place _place;
        private bool _paused, _slow;     // what the menu and hideout settings ask for right now
        private bool _awake;             // a hotkey brought the overlay up where it is normally disabled
        private const float NoticeSeconds = 5f;
        private float _noticeLeft;       // how much longer to say that it is disabled here
        private bool _screenConnected;
        private bool _inventoryHides, _shownAnyway;
        private int _skipped;
        private const int MenuSeconds = 3, SummarySeconds = 5; // between samples in the menu, and while hidden in a raid
        private bool _measuring;                               // the overlay is showing numbers, or keeping its graphs going
        private float _stoppedAt, _raidStarted, _raidLength;
        private bool _otherLayout; // the hotkey has moved the large view to the layout not chosen in the settings
        private string _currentMap = "";
        private float _peakVram, _peakCpu, _peakGpu, _peakRam;
        private string _lastMap = "";
        private int _stutters;
        private float _lastBigStutter = -100f;
        private float _alertUntil;

        private readonly StringBuilder _topLine = new StringBuilder(128);
        private readonly StringBuilder _bottomLines = new StringBuilder(256);

        private void Awake()
        {
            BindConfig();
            UiSounds.Log = Logger;

            _monitor = new SystemMonitor(BepInEx.Paths.ExecutablePath) { WantDrive = _driveLine.Value };
            _monitor.Start();
            _graph = new FrameGraph(Mathf.Max(4, (int)(_graphSeconds.Value / SampleInterval)));
            _overlay = new ToastOverlay(Logger);
            _side = new LargeView(_avgHistory, _slowHistory, _cpuHistory, _gpuHistory, _driveReads, _driveWrites);
            _top = new LargeView(_avgHistory, _slowHistory, _cpuHistory, _gpuHistory, _driveReads, _driveWrites);
            _mipmapManager = new MipmapManagerBridge(Logger);
            try
            {
                BuildOverlay();
            }
            catch (Exception ex)
            {
                Logger.LogError("Overlay failed to build: " + ex);
            }
            _data.Monitor = _monitor;
            ResolveGameTypes();
            Logger.LogMessage(Name + " v" + Version + " launched successfully.");
        }

        private void Start()
        {
            // Runs after every plugin has loaded, so load order doesn't matter.
            _mipmapManager.Connect();
            ApplyMipmapManager();
        }

        private void BindConfig()
        {
            const string s1 = "1. Overlay";
            _showOverlay = Bind(s1, "Show Overlay", true, "Shows the overlay.", 13);
            _toggleHotkey = Bind(s1, "Show/Hide Hotkey", new KeyboardShortcut(KeyCode.F9), "Shows or hides the overlay, in whichever size you used last.", 12);
            _slimHotkey = Bind(s1, "Slim Strip Hotkey", new KeyboardShortcut(KeyCode.F9, KeyCode.LeftControl),
                "Switches between the full overlay and a slim strip with only the FPS line. If the overlay is hidden or large, it goes to the strip.", 11);
            _largeHotkey = Bind(s1, "Large View Hotkey", new KeyboardShortcut(KeyCode.F9, KeyCode.LeftControl, KeyCode.LeftShift),
                "Opens the large view, with nearly everything about your performance. Press again to move it between the side and the top. The slim strip's hotkey leads back to the small sizes.", 10);
            _modCostHotkey = Bind(s1, "Mod Cost Hotkey", new KeyboardShortcut(KeyCode.F10, KeyCode.LeftControl),
                "Opens the side column with a panel beside it that shows what each mod costs. Press again to go back. Needs the Mod Cost recorder, a separate file.", 9);
            _slimMode = Bind(s1, "Slim Strip", false, "Show only the FPS line. The icon still turns red on alerts.", 8);
            _largeMode = Bind(s1, "Large View", false, "Show the large view with everything. Of the rows below, only Drive Line changes it.", 7);
            _largeLayout = Bind(s1, "Large View Layout", LargeLayout.SideColumn,
                "Which one the hotkey opens first. SideColumn is a tall column in the corner you choose. TopCenter shows the same things in a wide bar at the top middle.", 6);
            _menuMode = Bind(s1, "In Menu And Raid Loading", MenuMode.Disabled,
                "What the overlay does in the main menu and while a raid loads. Disabled turns it off, after a short message that says so. SlowerUpdates refreshes every 3 seconds. The hotkeys bring it up anyway.", 1);
            _hideoutMode = Bind(s1, "In Hideout", MenuMode.Disabled, "The same choice for the hideout.", 0);
            _traderMode = Bind(s1, "In Trader Visits", MenuMode.Disabled, "The same choice for visiting a trader in person. Disabled shows no message here.", -1);
            _hideInInventory = Bind(s1, "Hide In Inventory", true,
                "Hides the overlay while your inventory is open in a raid or the hideout. Press the overlay's hotkey to bring it back while the inventory is open.", -2);
            _keepMeasuring = Bind(s1, "Keep Graphs Running While Hidden", false,
                "Keeps measuring while the overlay is hidden, so the graphs have no gaps when you bring it back. Adds a little work while it is hidden. Where the overlay is disabled, such as in the menu, nothing is measured.", -3);
            _corner = Bind(s1, "Screen Corner", ScreenCorner.TopLeft, "Which corner of the screen the overlay sits in.", 5);
            _x = Bind(s1, "Distance From Side", 15, "Gap to the left or right edge of the screen (at 1080p scale).", 4, new AcceptableValueRange<int>(0, 1800));
            _y = Bind(s1, "Distance From Top Or Bottom", 15, "Gap to the top or bottom edge of the screen (at 1080p scale).", 3, new AcceptableValueRange<int>(0, 1000));
            _scale = Bind(s1, "Scale", 1f, "Overall overlay size.", 2, new AcceptableValueRange<float>(0.5f, 2f));

            const string s2 = "2. Rows";
            _cpuBar = Bind(s2, "CPU Bar", true, "How busy the whole processor is.", 9);
            _gpuBar = Bind(s2, "GPU Bar", true, "How busy the graphics card is. Full is normal in games.", 8);
            _ramBar = Bind(s2, "RAM Bar", true, "How much system memory is in use, by everything. Turns red when nearly full.", 7);
            _graphRow = Bind(s2, "FPS Graph", true, "Green is average FPS, red is the slowest frame.", 6);
            _vramRow = Bind(s2, "VRAM Line", true, "Graphics memory in use.", 5);
            _limitTag = Bind(s2, "GPU / CPU Limited Tag", false,
                "Shows what is holding your FPS back, at the end of the VRAM line in place of Tarkov's share. Shows nothing when neither is flat out, such as with an FPS cap.", 4);
            _graphSeconds = Bind(s2, "Graph Length (Seconds)", 30, "How much history the FPS graph shows. Takes effect after restart.", 3, new AcceptableValueRange<int>(10, 120));

            _driveLine = Bind(s2, "Drive Line (Large View)", true,
                "Shows the drive the game is on, in the large view only: how fast it is being read and written, by everything, and its temperature. Most NVMe SSDs report a temperature, many other drives don't.", 2);

            const string s3 = "3. Icon And Alerts";
            _icon = Bind(s3, "Icon", "Default", "Which of Tarkov's notification icons the overlay uses.", 4, new AcceptableValueList<string>(IconNames));
            _alertIcon = Bind(s3, "Red Alert Icon", true, "Turns the icon red while VRAM or RAM is nearly full, or right after a big stutter in a raid.", 3);
            _alertFreeVramMB = Bind(s3, "Alert When VRAM Free Below (MB)", 300, "VRAM counts as nearly full when less than this is left.", 2, new AcceptableValueRange<int>(50, 2048));
            _alertRamPercent = Bind(s3, "Alert When RAM Use Above (%)", 95, "RAM counts as nearly full at this level. Its bar turns red too.", 1, new AcceptableValueRange<int>(70, 100));

            const string s4 = "4. Sounds";
            _sounds = Bind(s4, "Play Sounds", true, "Plays a Tarkov UI sound when the overlay slides in and out.", 3);
            _openSound = Bind(s4, "Slide In Sound", "MenuInspectorWindowOpen", "Sound played when the overlay slides in.", 2, new AcceptableValueList<string>(UiSounds.Names));
            _closeSound = Bind(s4, "Slide Out Sound", "MenuInspectorWindowClose", "Sound played when the overlay slides out.", 1, new AcceptableValueList<string>(UiSounds.Names));

            _raidSummary = Bind("5. Raid Summary", "Show Raid Summary", true,
                "After each raid, shows a Tarkov notification with average FPS, 1% low, stutters and peak usage.", 1);

            const string s6 = "6. Mipmap Manager";
            _replaceMipmapManager = Bind(s6, "Replace Its Overlay", true,
                "Only matters if Mipmap Manager is installed. Hides its overlay and raid summary and takes over F9, so nothing shows twice. Its settings are not changed.", 2);
            _mipBudgetRow = Bind(s6, "Mip Budget Line", false, "Only matters if Mipmap Manager is installed. Adds its texture budget under the VRAM line.", 1);

            _showOverlay.SettingChanged += (_, __) => OnShowChanged();
            _slimMode.SettingChanged += (_, __) => OnSlimChanged();
            _largeMode.SettingChanged += (_, __) => OnLargeChanged();
            _largeLayout.SettingChanged += (_, __) =>
            {
                _otherLayout = false;
                OnLayoutChanged();
            };
            _menuMode.SettingChanged += (_, __) => FollowGame();
            _hideoutMode.SettingChanged += (_, __) => FollowGame();
            _traderMode.SettingChanged += (_, __) => FollowGame();
            _hideInInventory.SettingChanged += (_, __) => FollowGame();
            _corner.SettingChanged += (_, __) => ApplyPlacement();
            _x.SettingChanged += (_, __) => ApplyPlacement();
            _y.SettingChanged += (_, __) => ApplyPlacement();
            _scale.SettingChanged += (_, __) => ApplyPlacement();
            foreach (var row in new[] { _cpuBar, _gpuBar, _ramBar, _graphRow, _vramRow, _limitTag, _mipBudgetRow })
                row.SettingChanged += (_, __) => ApplyRows();
            _icon.SettingChanged += (_, __) => _overlay?.SetIcon(_icon.Value);
            _raidSummary.SettingChanged += (_, __) => ApplyMipmapManager();
            _replaceMipmapManager.SettingChanged += (_, __) => ApplyMipmapManager();
        }

        private ConfigEntry<T> Bind<T>(string section, string key, T value, string text, int order, AcceptableValueBase range = null)
        {
            return Config.Bind(section, key, value, new ConfigDescription(text, range, new ConfigurationManagerAttributes { Order = order }));
        }

        private void OnDestroy()
        {
            _modCosts.Want(false, 0f);
            _monitor?.Dispose();
            _overlay?.Destroy();
            _side?.Destroy();
            _top?.Destroy();
            _graph?.Destroy();
        }

        #region Settings and hotkeys

        // While paused in the menu, the strip stands in for whichever size is chosen, and goes away after a moment.
        private bool WantLarge => (_largeMode.Value || _modCost) && !_paused;
        private bool WantSlim => _slimMode.Value || _paused;
        private bool WantShown => _showOverlay.Value && !_inventoryHides && (!_paused || (_noticeLeft > 0f && InGame));
        /// <summary>False until the main menu first opens.</summary>
        private bool InGame => _screen.Zone != Zone.Unknown || (_screenConnected && !_screen.IsConnected);

        /// <summary>
        /// Shows or hides the right one of the two. When going large, the small overlay steps aside at once and the
        /// large view grows out of its place. On the way back, Tick brings the small one in once the large one has closed.
        /// </summary>
        private void ApplyVisibility()
        {
            if (!_overlay.IsStyled) return;
            _large.SetVisible(WantShown && WantLarge, _overlay.PanelSize);
            if (WantLarge) _overlay.SetVisible(false, instant: true);
            else if (!WantShown || !_large.IsOnScreen) _overlay.SetVisible(WantShown);
        }

        private void OnShowChanged()
        {
            if (_overlay == null) return;
            ApplyVisibility();
            if (_showOverlay.Value) RefreshNow();
            PlaySound(_showOverlay.Value);
        }

        private void OnSlimChanged()
        {
            if (_overlay == null) return;
            bool onScreen = _overlay.IsOnScreen;
            _overlay.SetCompact(WantSlim, instant: !onScreen);
            if (_paused || !onScreen || !_overlay.IsStyled) return;
            RefreshNow();
            PlaySound(true);
        }

        private void OnLargeChanged()
        {
            if (_overlay == null || !WantShown || _paused) return;
            ApplyVisibility();
            RefreshNow();
            PlaySound(_largeMode.Value);
        }

        private LargeLayout CurrentLayout =>
            _modCost ? LargeLayout.SideColumn :
            _otherLayout == (_largeLayout.Value == LargeLayout.SideColumn) ? LargeLayout.TopCenter : LargeLayout.SideColumn;

        /// <summary>Goes on top of the chosen size without changing it, so leaving it leads back there.</summary>
        private void SetModCost(bool on)
        {
            if (on == _modCost) return;
            LargeView before = _large;
            _modCost = on;
            _side.ShowModCost(on);
            if (_large != before) before.Close();
            ApplyVisibility();
            RefreshNow();
        }

        private void PressModCost()
        {
            bool wake = _paused, shown = _showOverlay.Value;
            if (_modCost && shown && !wake)
            {
                if (_modCostShowed) _showOverlay.Value = false; // it was hidden before
                SetModCost(false);
                if (_modCostWoke && _awake)
                {
                    _awake = false; // and disabled here
                    FollowGame();
                }
                if (!_modCostShowed) PlaySound(WantShown);
                return;
            }

            _modCostShowed = !shown;
            _modCostWoke = wake;
            SetModCost(true);
            _showOverlay.Value = true;
            if (wake)
            {
                _awake = true;
                _noticeLeft = 0f;
                FollowGame();
            }
            if (shown) PlaySound(true); // otherwise turning it on already did
        }

        private void UpdateModCost(float dt)
        {
            if (_modCosts.Want(_modCost && _measuring && _side.IsOnScreen, Time.unscaledTime)) _side.RefreshModCost(_modCosts);
            _modCostTimer += dt;
            if (!_modCost || _modCostTimer < 0.25f) return;
            _modCostTimer = 0f;
            if (_modCosts.Poll(Time.unscaledTime)) _side.RefreshModCost(_modCosts);
        }

        private void UseOtherLayout(bool other)
        {
            if (other == _otherLayout) return;
            _otherLayout = other;
            OnLayoutChanged();
        }

        private void OnLayoutChanged()
        {
            if (_overlay == null) return;
            (_large == _side ? _top : _side).Close();
            ApplyVisibility();
            RefreshNow();
        }

        private Place FindPlace()
        {
            if (_singletonInstantiated == null) return Place.Raid;
            if (_visiting) return Place.Trader;
            bool hideout = string.Equals(_currentMap, "hideout", StringComparison.OrdinalIgnoreCase);
            if (_screen.Zone == Zone.Loading || (_inRaid && !_raidCounting && !hideout)) return Place.RaidLoading;
            if (!_inRaid) return Place.Menu;
            // In a raid, Esc opens the main menu's screen, so the zone alone doesn't say.
            // The hideout can stay loaded behind the menu, so there the zone decides.
            if (!hideout) return Place.Raid;
            return _screen.Zone == Zone.Menu ? Place.Menu : Place.Hideout;
        }

        /// <summary>
        /// Follows what the game is doing, for the menu and inventory settings.
        /// If raids can't be detected, the overlay always works normally.
        /// </summary>
        private void FollowGame()
        {
            if (_overlay == null || _monitor == null) return;
            Place place = FindPlace();
            bool arrived = place != _place;
            if (arrived)
            {
                // Trader visits are short trips from the menu, so they come and go without the message.
                bool trader = place == Place.Trader || (_place == Place.Trader && place == Place.Menu);
                _place = place;
                _awake = false;
                _noticeLeft = trader ? 0f : NoticeSeconds;
            }

            MenuMode mode = place == Place.Raid ? MenuMode.Normal : place == Place.Hideout ? _hideoutMode.Value :
                            place == Place.Trader ? _traderMode.Value : _menuMode.Value;
            bool slow = mode == MenuMode.SlowerUpdates;
            if (slow != _slow)
            {
                _slow = slow;
                _skipped = 0;
                _monitor.Poke();
            }

            bool paused = mode == MenuMode.Disabled && !_awake;
            if (!_screen.InventoryOpen) _shownAnyway = false;
            bool hide = _screen.InventoryOpen && (place == Place.Raid || place == Place.Hideout) && !paused && _hideInInventory.Value && !_shownAnyway;
            if (paused == _paused && hide == _inventoryHides && !(paused && arrived)) return;
            bool playSound = hide != _inventoryHides && !paused && !_paused && _showOverlay.Value;
            _paused = paused;
            _inventoryHides = hide;

            _overlay.SetCompact(WantSlim, instant: !_overlay.IsOnScreen);
            if (!_overlay.IsStyled) return;
            ApplyVisibility();
            if (WantShown) RefreshNow();
            if (playSound) PlaySound(!hide);
        }

        private void RefreshNow()
        {
            if (!_overlay.IsStyled) return;
            RefreshOverlay();
            _large.RefreshSystem(_data);
            _monitor.Poke();
        }

        private void PlaySound(bool open)
        {
            if (_sounds.Value && _overlay.IsStyled) UiSounds.Play(open ? _openSound.Value : _closeSound.Value);
        }

        private void ApplyRows()
        {
            if (_overlay == null) return;
            _overlay.SetRows(_cpuBar.Value, _gpuBar.Value, _ramBar.Value, _graphRow.Value);
            if (_overlay.IsStyled) RefreshOverlay();
        }

        private void ApplyPlacement()
        {
            _overlay?.SetPlacement(_corner.Value, _x.Value, _y.Value, _scale.Value);
            _side?.SetPlacement(_corner.Value, _x.Value, _y.Value, _scale.Value);
            _top?.SetPlacement(_corner.Value, _x.Value, _y.Value, _scale.Value);
        }

        private void ApplyMipmapManager()
        {
            _mipmapManager?.Apply(_replaceMipmapManager.Value, _replaceMipmapManager.Value && _raidSummary.Value);
        }

        private void CheckHotkeys()
        {
            // Not KeyboardShortcut.IsDown: it ignores the press while any other key is held, such as W while running.
            // F9 is also part of Ctrl+F9 and Ctrl+Shift+F9, so when several match, the one with the most keys wins.
            int toggle = KeysDown(_toggleHotkey.Value), slim = KeysDown(_slimHotkey.Value), large = KeysDown(_largeHotkey.Value);
            int cost = KeysDown(_modCostHotkey.Value);
            if (toggle + slim + large + cost == 0) return;

            if (_inventoryHides && _showOverlay.Value)
            {
                // Asking for it while the inventory hides it: show it as it was, until the inventory closes.
                _shownAnyway = true;
                if (cost > 0 && !_modCost)
                {
                    _modCostShowed = _modCostWoke = false;
                    SetModCost(true);
                }
                FollowGame();
                return;
            }

            if (cost > Mathf.Max(toggle, Mathf.Max(slim, large)))
            {
                PressModCost();
                return;
            }

            // Where the overlay is disabled, the hotkeys bring it up until the player goes somewhere else.
            bool wake = _paused, wasShown = _showOverlay.Value, off = wake || !wasShown;
            bool wasModCost = _modCost;
            if (large > toggle || slim > toggle) SetModCost(false); // F9 keeps it, like any other size
            if (large > slim && large > toggle)
            {
                if (off || !_largeMode.Value)
                {
                    UseOtherLayout(false);
                    _largeMode.Value = true;
                    _showOverlay.Value = true;
                }
                else
                {
                    // Keeps moving between the two. The slim strip's hotkey leads back to the small sizes.
                    UseOtherLayout(!_otherLayout);
                    if (!_paused) PlaySound(true);
                }
            }
            else if (slim > toggle)
            {
                if (off || _largeMode.Value || wasModCost)
                {
                    _slimMode.Value = true;
                    _largeMode.Value = false;
                    _showOverlay.Value = true;
                }
                else
                {
                    _slimMode.Value = !_slimMode.Value;
                }
            }
            else if (_awake && wasShown)
            {
                // Back to disabled here. The setting stays on, so the overlay returns in the raid.
                _awake = false;
                FollowGame();
                PlaySound(false);
            }
            else
            {
                _showOverlay.Value = off;
            }

            if (!wake) return;
            _awake = true;
            _noticeLeft = 0f;
            FollowGame();
            if (wasShown) PlaySound(true); // otherwise turning it on already did
        }

        /// <summary>How many keys the shortcut has if it was just pressed, otherwise 0.</summary>
        private static int KeysDown(KeyboardShortcut shortcut)
        {
            KeyCode main = shortcut.MainKey;
            if (main == KeyCode.None || !UnityInput.Current.GetKeyDown(main)) return 0;
            int keys = 1;
            foreach (KeyCode k in shortcut.Modifiers)
            {
                if (!IsHeld(k)) return 0;
                keys++;
            }
            return keys;
        }

        /// <summary>Either Ctrl, Shift or Alt key will do.</summary>
        private static bool IsHeld(KeyCode k)
        {
            var input = UnityInput.Current;
            switch (k)
            {
                case KeyCode.LeftControl:
                case KeyCode.RightControl:
                    return input.GetKey(KeyCode.LeftControl) || input.GetKey(KeyCode.RightControl);
                case KeyCode.LeftShift:
                case KeyCode.RightShift:
                    return input.GetKey(KeyCode.LeftShift) || input.GetKey(KeyCode.RightShift);
                case KeyCode.LeftAlt:
                case KeyCode.RightAlt:
                    return input.GetKey(KeyCode.LeftAlt) || input.GetKey(KeyCode.RightAlt);
                default:
                    return input.GetKey(k);
            }
        }

        #endregion

        private void Update()
        {
            try
            {
                CheckHotkeys();
                Tick(Time.unscaledDeltaTime);
            }
            catch (Exception ex)
            {
                if (Time.unscaledTime < _nextErrorLog) return;
                _nextErrorLog = Time.unscaledTime + 30f;
                Logger.LogError("Update error: " + ex);
            }
        }

        /// <summary>
        /// While nothing is showing, only the hotkeys and the game's state are watched. In a raid, the summary at the
        /// end adds a count of the frame times and a sample every few seconds.
        /// </summary>
        private void Tick(float dt)
        {
            bool summary = _raidCounting && _raidSummary.Value && _place == Place.Raid;
            if (dt > 0.0001f && dt < 1.0f)
            {
                if (_measuring) _frames.Add(dt);
                if (summary || (_raidCounting && _measuring))
                {
                    _frames.AddRaid(dt);
                    CheckStutter(dt);
                }
            }

            if (!_overlay.IsBuilt || !_side.IsBuilt || !_top.IsBuilt)
            {
                // Something removed the overlay's object (game or another mod). Rebuild it.
                if (++_rebuilds > 5) return;
                Logger.LogWarning("Overlay object was removed, rebuilding it (" + _rebuilds + ").");
                BuildOverlay();
            }

            if (_paused && _noticeLeft > 0f && InGame && _overlay.IsStyled)
            {
                if (!_overlay.IsOnScreen && WantShown)
                {
                    RefreshOverlay(); // the main menu has just opened
                    ApplyVisibility();
                }
                _noticeLeft -= dt;
                if (_noticeLeft <= 0f) ApplyVisibility();
            }

            _overlay.Tick(dt);
            UpdateModCost(dt);
            if (_large.Tick(dt) && WantShown && !WantLarge) _overlay.SetVisible(true, instant: true);

            _screenTimer += dt;
            if (_screenTimer >= (_showOverlay.Value ? 0.1f : 1f))
            {
                _screenTimer = 0f;
                if (_screen.Poll()) FollowGame(); // the inventory should hide it at once
            }

            bool shown = (_overlay.IsOnScreen && _overlay.IsStyled) || _large.IsOnScreen;
            bool measuring = !_paused && (shown || (_keepMeasuring.Value && _overlay.IsStyled));
            if (measuring != _measuring) SetMeasuring(measuring);
            bool active = measuring || summary;
            int interval = !measuring ? SummarySeconds : _slow ? MenuSeconds : 1;
            _monitor.WantDrive = _driveLine.Value;
            _monitor.Detailed = measuring && (_large.IsOnScreen || _keepMeasuring.Value); // the drive graph needs it
            if (active != _monitor.Active || interval < _monitor.Interval)
            {
                _monitor.Interval = interval;
                _monitor.Active = active;
                if (active) _monitor.Poke();
            }
            else _monitor.Interval = interval;

            if (_monitor.SampleId != _lastSampleId)
            {
                _lastSampleId = _monitor.SampleId;
                if (_raidCounting) TrackPeaks();
                if (measuring) OnSample(interval);
            }

            if (measuring)
            {
                _sampleTimer += dt;
                if (_sampleTimer >= SampleInterval)
                {
                    _sampleTimer = 0f;
                    if (_frames.TakeWindow(out float avg, out float worst))
                    {
                        _graph.Push(avg, worst);
                        _avgHistory.Push(avg);
                        _slowHistory.Push(worst);
                    }
                    if (shown && (!_slow || ++_skipped >= MenuSeconds / SampleInterval))
                    {
                        _skipped = 0;
                        RefreshOverlay();
                    }
                }
            }

            _slowTimer += dt;
            if (_slowTimer >= 1f)
            {
                _slowTimer = 0f;
                if (!_screenConnected && _overlay.IsStyled)
                {
                    // Not before Tarkov's own UI is up, so this never creates its screen manager early.
                    _screenConnected = true;
                    string issue = _screen.Connect();
                    if (issue != null) Logger.LogWarning("Menu and inventory detection unavailable: " + issue);
                }
                TrackRaid();
                FollowGame();
                if (!_monitorLogged && _monitor.Ready)
                {
                    _monitorLogged = true;
                    Logger.LogInfo("GPU: " + _monitor.AdapterName + ", " + _monitor.TotalMb.ToString("F0") + " MB.");
                    if (_driveLine.Value)
                        Logger.LogInfo("Game drive: " + _monitor.DriveLabel + ", " +
                            (_monitor.DriveCelsius >= 0f ? _monitor.DriveCelsius.ToString("F0") + " C, " : "no temperature, ") + _monitor.DriveStatus + (_monitor.HasDrive ? "." : ", no speeds."));
                    if (_monitor.LastError != null) Logger.LogWarning("System monitor: " + _monitor.LastError);
                }
            }

            FindGameStyle(dt);
        }

        private void SetMeasuring(bool on)
        {
            _measuring = on;
            if (!on)
            {
                _stoppedAt = Time.unscaledTime;
                return;
            }

            // Leave the time in between blank on the graphs.
            float gap = Time.unscaledTime - _stoppedAt;
            int halves = Mathf.CeilToInt(Mathf.Min(gap, 600f) / SampleInterval), seconds = Mathf.CeilToInt(Mathf.Min(gap, 600f));
            _graph.Skip(halves);
            _avgHistory.Skip(halves);
            _slowHistory.Skip(halves);
            _cpuHistory.Skip(seconds);
            _gpuHistory.Skip(seconds);
            _driveReads.Skip(seconds);
            _driveWrites.Skip(seconds);
            _limits.Reset();
            _frames.ResetWindow();
            if (gap > 10f) _frames.ResetRecent();
            _sampleTimer = SampleInterval - 0.2f; // fresh numbers soon
        }

        /// <summary>A new sample from the system monitor. seconds is how long it covers.</summary>
        private void OnSample(int seconds)
        {
            _limits.Add(_monitor.GpuPercent, _monitor.MainThreadPercent);
            // The graphs hold one point per second.
            for (int i = 0; i < seconds; i++)
            {
                _cpuHistory.Push(_monitor.CpuPercent);
                _gpuHistory.Push(_monitor.GpuPercent);
                _driveReads.Push(_monitor.DriveRead);
                _driveWrites.Push(_monitor.DriveWrite);
            }
            if (!_large.IsOnScreen) return;
            ReadMemory();
            _large.RefreshSystem(_data);
        }

        /// <summary>
        /// Tarkov's menu can take longer than 15 seconds to load, so a plain look fills in after that,
        /// and the search for the real one carries on (never mid-raid).
        /// </summary>
        private void FindGameStyle(float dt)
        {
            if (_overlay.IsStyled && !_overlay.IsFallback) return;
            if (_overlay.IsFallback && _inRaid) return;

            _styleTimer += dt;
            _styleSearchElapsed += dt;
            if (_styleTimer < (_overlay.IsFallback ? 5f : 2f)) return;
            _styleTimer = 0f;

            bool wasFallback = _overlay.IsFallback;
            bool styled = _overlay.TryApplyGameStyle(_icon.Value, false);
            if (!styled && !wasFallback && _styleSearchElapsed > 15f) styled = _overlay.ApplyFallbackStyle();
            if (styled)
            {
                _side.ApplyStyle(_overlay);
                _top.ApplyStyle(_overlay);
                RefreshNow();
                if (!wasFallback)
                {
                    ApplyVisibility();
                }
            }
            else if (!wasFallback && _styleSearchElapsed > 15f && !_styleIssueLogged)
            {
                _styleIssueLogged = true;
                Logger.LogWarning("Overlay still waiting for Tarkov's UI: " + _overlay.LastStyleIssue);
            }
        }

        private void BuildOverlay()
        {
            // Both share one style, so if either was removed, start both again.
            _overlay.Destroy();
            _side.Destroy();
            _top.Destroy();
            _side.Build(transform, LargeLayout.SideColumn);
            _top.Build(transform, LargeLayout.TopCenter);
            _overlay.Build(_graph.Texture, transform);
            _side.ShowModCost(_modCost);
            ApplyPlacement();
            _overlay.SetRows(_cpuBar.Value, _gpuBar.Value, _ramBar.Value, _graphRow.Value);
            _overlay.SetCompact(WantSlim, instant: true);
            _overlay.SetVisible(false, instant: true); // slides in once it has Tarkov's look
            _styleTimer = _styleSearchElapsed = 0f;
            _styleIssueLogged = false;
        }

        private void RefreshOverlay()
        {
            if (_paused)
            {
                _overlay.SetAlert(false);
                _topLine.Length = 0;
                _topLine.Append(_place == Place.RaidLoading ? "Raid loading - Overlay Disabled" : _place == Place.Hideout ? "Hideout - Overlay Disabled" : "Menu - Overlay Disabled");
                _overlay.SetText(_topLine, _bottomLines); // the last details stay as they were while they fold away
                return;
            }

            _frames.ComputeRecent(out float fps, out float ms, out float low);
            ReadMemory();
            float total = _data.TotalVramMb, used = _data.UsedVramMb;
            bool ramFull = _data.RamFull;
            bool mipmaps = _mipmapManager.IsInstalled;

            UpdateAlert(ramFull, mipmaps);

            if (_large.IsOnScreen || WantLarge)
            {
                _data.Title = LargeTitle();
                _data.Limit = _limits.Current;
                _data.Fps = fps;
                _data.FrameMs = ms;
                _data.OnePercentLow = low;
                _data.PointOnePercentLow = _frames.PointOnePercentLowFps();
                _data.RaidAvgFps = _frames.RaidAvgFps;
                _data.Icon = _overlay.IconSprite;
                _data.IconColor = _overlay.IconColor;
                _large.RefreshFrames(_data);
            }
            if (WantLarge && !_overlay.IsOnScreen) return; // the small one can't be seen

            _topLine.Length = 0;
            _topLine.Append("FPS ").Append(Mathf.RoundToInt(fps))
                .Append("    1% LOW ").Append(Mathf.RoundToInt(low))
                .Append("    ").Append(ms.ToString("F1")).Append(" ms");

            _bottomLines.Length = 0;
            if (_vramRow.Value)
            {
                _bottomLines.Append("VRAM ").Append(Gb(used)).Append(" / ").Append(Gb(total)).Append(" GB");
                // The tag takes the place of Tarkov's share, so the panel never gets wider.
                if (!_limitTag.Value && _monitor.HasProcess && _monitor.HasSystem)
                    _bottomLines.Append("  (Tarkov ").Append(Gb(_monitor.ProcessUsedMb)).Append(')');
            }
            if (_limitTag.Value)
            {
                if (_bottomLines.Length > 0 && _limits.Current != Limit.None) _bottomLines.Append("   ");
                if (_limits.Current == Limit.Gpu) _bottomLines.Append("<color=#66C02F>GPU limited</color>");
                else if (_limits.Current == Limit.Cpu) _bottomLines.Append("<color=#E0B040>CPU limited</color>");
                else if (_bottomLines.Length == 0) _bottomLines.Append(' '); // keep the line, so the panel doesn't jump
            }
            if (_mipBudgetRow.Value && mipmaps)
            {
                if (_bottomLines.Length > 0) _bottomLines.Append('\n');
                _bottomLines.Append("Mip budget ").Append((Texture.currentTextureMemory / (1024f * 1024f)).ToString("F0"))
                       .Append(" / ").Append(QualitySettings.streamingMipmapsMemoryBudget.ToString("F0")).Append(" MB");
            }

            _overlay.SetText(_topLine, _bottomLines);
            _overlay.SetUsage(_monitor.CpuPercent, _monitor.GpuPercent, _monitor.RamPercent, ramFull);
            if (_graphRow.Value && !_overlay.IsCompact) _graph.Redraw(); // skip drawing it while it can't be seen
        }

        private void ReadMemory()
        {
            float total = TotalVramMb, used = _monitor.HasSystem ? _monitor.SystemUsedMb : _monitor.ProcessUsedMb;
            _data.ShowDrive = _driveLine.Value;
            _data.TotalVramMb = total;
            _data.UsedVramMb = used;
            _data.VramFull = total > 0f && used > 0f && total - used < _alertFreeVramMB.Value;
            _data.RamFull = _monitor.RamPercent >= _alertRamPercent.Value;
        }

        private string LargeTitle()
        {
            if (_visiting) return "Trader visit";
            string map = _inRaid ? _currentMap : _lastMap;
            if (!_raidCounting && (_inRaid || _raidLength <= 0f)) return _inRaid ? "Loading raid" : "Menu";
            TimeSpan t = TimeSpan.FromSeconds(_raidCounting ? Time.unscaledTime - _raidStarted : _raidLength);
            return (_inRaid ? "" : "Last raid: ") + MapName(map) + ", " + (int)t.TotalMinutes + "m " + t.Seconds + "s";
        }

        private static string MapName(string id)
        {
            return Maps.TryGetValue(id, out string name) ? name : id.Length > 0 ? id : "Unknown map";
        }

        /// <summary>Red icon while something is wrong. Stays red for at least 3 seconds so it doesn't flicker.</summary>
        private void UpdateAlert(bool ramFull, bool mipmaps)
        {
            float now = Time.unscaledTime;
            bool stutter = now - _lastBigStutter < 3f;
            // Standing in for Mipmap Manager's overlay: keep its warning about textures being cut.
            bool texturesCut = mipmaps && _replaceMipmapManager.Value &&
                Texture.desiredTextureMemory / (1024f * 1024f) - QualitySettings.streamingMipmapsMemoryBudget > 512f;

            if (_data.VramFull || ramFull || texturesCut || stutter) _alertUntil = now + 3f;
            _overlay.SetAlert(_alertIcon.Value && now < _alertUntil);
        }

        private float TotalVramMb => _monitor.TotalMb > 0f ? _monitor.TotalMb : SystemInfo.graphicsMemorySize;

        private static string Gb(float mb) => (mb / 1024f).ToString("F1");

        #region Raid

        private void ResolveGameTypes()
        {
            try
            {
                Type world = GameTypes.Find("EFT.GameWorld");
                Type closed = GameTypes.Singleton(world);
                if (closed == null) return;
                _singletonInstantiated = closed.GetProperty("Instantiated", BindingFlags.Static | BindingFlags.Public);
                _singletonInstance = closed.GetProperty("Instance", BindingFlags.Static | BindingFlags.Public);
                _locationIdProp = world.GetProperty("LocationId", BindingFlags.Instance | BindingFlags.Public);
                _mainPlayerField = world.GetField("MainPlayer", BindingFlags.Instance | BindingFlags.Public);
            }
            catch (Exception ex)
            {
                Logger.LogWarning("Raid detection unavailable: " + ex.Message);
            }
        }

        private void TrackRaid()
        {
            if (_singletonInstantiated == null || _singletonInstance == null) return;

            object world = null;
            try
            {
                if ((bool)_singletonInstantiated.GetValue(null)) world = _singletonInstance.GetValue(null);
            }
            catch { world = null; }

            // Visiting a trader loads a small world of its own, player included, but it isn't a raid.
            _visiting = IsAlive(world) && world.GetType().Name == "NarrateGameWorld";
            if (_visiting || !IsAlive(world))
            {
                if (_inRaid) EndRaid();
                return;
            }

            if (!_inRaid)
            {
                _inRaid = true;
                _raidCounting = false;
                _currentMap = "";
            }

            string map = null;
            try { map = _locationIdProp?.GetValue(world) as string; } catch { }
            if (string.IsNullOrEmpty(map) && world.GetType().Name.IndexOf("Hideout", StringComparison.OrdinalIgnoreCase) >= 0)
                map = "hideout";
            if (!string.IsNullOrEmpty(map)) _currentMap = map;

            // Count frames only once the player is actually spawned (not during loading).
            if (_raidCounting || _screen.Zone == Zone.Loading) return;
            object player = null;
            try { player = _mainPlayerField?.GetValue(world); } catch { }
            if (!IsAlive(player)) return;
            _raidCounting = true;
            _raidStarted = Time.unscaledTime;
            _peakVram = _peakCpu = _peakGpu = _peakRam = 0f;
            _stutters = 0;
            _frames.ResetRaid();
        }

        private static bool IsAlive(object o) => o is UnityEngine.Object unity ? unity != null : o != null;

        private void TrackPeaks()
        {
            _peakVram = Mathf.Max(_peakVram, _monitor.HasSystem ? _monitor.SystemUsedMb : _monitor.ProcessUsedMb);
            _peakCpu = Mathf.Max(_peakCpu, _monitor.CpuPercent);
            _peakGpu = Mathf.Max(_peakGpu, _monitor.GpuPercent);
            _peakRam = Mathf.Max(_peakRam, _monitor.RamPercent);
        }

        private void CheckStutter(float dt)
        {
            float ms = dt * 1000f;
            if (ms >= 100f) _lastBigStutter = Time.unscaledTime;
            if (ms >= 30f && ms >= _frames.RollingAvgMs * 2.5f) _stutters++;
        }

        private void EndRaid()
        {
            bool show = _raidSummary.Value && _raidCounting && _frames.RaidSeconds > 30 &&
                        !string.Equals(_currentMap, "hideout", StringComparison.OrdinalIgnoreCase);
            string text = show ? BuildRaidSummary() : null;
            if (_raidCounting) _raidLength = Time.unscaledTime - _raidStarted;
            _inRaid = _raidCounting = false;
            _lastMap = _currentMap;
            _currentMap = "";
            if (text == null) return;
            Logger.LogInfo(text.Replace("\n", "  |  "));
            StartCoroutine(ShowSummaryWhenReady(text));
        }

        private string BuildRaidSummary()
        {
            TimeSpan t = TimeSpan.FromSeconds(_frames.RaidSeconds);
            string map = MapName(_currentMap);
            var sb = new StringBuilder(200);
            sb.Append("Raid summary: ").Append(map).Append(", ").Append((int)t.TotalMinutes).Append("m ").Append(t.Seconds).Append("s\n");
            sb.Append("Avg FPS ").Append(_frames.RaidAvgFps.ToString("F0"))
              .Append("  |  1% low ").Append(_frames.RaidOnePercentLowFps().ToString("F0"))
              .Append("  |  Stutters ").Append(_stutters).Append('\n');
            sb.Append("Peak VRAM ").Append(Gb(_peakVram)).Append(" / ").Append(Gb(TotalVramMb)).Append(" GB\n");
            sb.Append("Peak CPU ").Append(Percent(_peakCpu)).Append("  |  GPU ").Append(Percent(_peakGpu)).Append("  |  RAM ").Append(Percent(_peakRam));
            return sb.ToString();
        }

        private static string Percent(float value) => value > 0f ? value.ToString("F0") + "%" : "n/a";

        private IEnumerator ShowSummaryWhenReady(string text)
        {
            // Give the game time to load the post-raid screens, where notifications are visible.
            yield return new WaitForSecondsRealtime(6f);
            try
            {
                Type manager = GameTypes.Find("EFT.Communications.NotificationManager");
                Type durations = GameTypes.Find("EFT.Communications.ENotificationDurationType");
                Type icons = GameTypes.Find("EFT.Communications.ENotificationIconType");
                MethodInfo show = manager?.GetMethod("DisplayMessageNotification", BindingFlags.Static | BindingFlags.Public);
                if (show == null || durations == null || icons == null) yield break;
                show.Invoke(null, new[] { text, Enum.Parse(durations, "Long"), Enum.Parse(icons, _icon.Value, true), null });
            }
            catch (Exception ex)
            {
                Logger.LogWarning("Could not show raid summary: " + (ex.InnerException ?? ex).Message);
            }
        }

        #endregion
    }
}

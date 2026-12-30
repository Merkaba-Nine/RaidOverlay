using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RaidOverlay
{
    internal enum LargeLayout { SideColumn, TopCenter }

    /// <summary>Everything the large view shows, gathered by the plugin.</summary>
    internal sealed class LargeViewData
    {
        public string Title;
        public Limit Limit;
        public float Fps, FrameMs, OnePercentLow, PointOnePercentLow, RaidAvgFps;
        public float TotalVramMb, UsedVramMb;
        public SystemMonitor Monitor;
        public bool RamFull, VramFull, ShowDrive;
        public Sprite Icon;
        public Color IconColor;
    }

    /// <summary>
    /// The large view on Ctrl+Shift+F9, either as a tall column in the overlay's corner or as a wide bar at the top center.
    /// Both show the same things. All positions are 1080p pixels from the panel's top left.
    /// Its canvas is off while closed, so it costs nothing then.
    /// </summary>
    internal sealed partial class LargeView
    {
        // Set by whichever layout is built.
        private LargeLayout _layout;
        private float _width, _height;
        private Rect _plotArea;               // FPS graph, y measured down from the panel's top
        private float _coreWidth, _coreHeight;
        private bool _nameCores;
        private string _coreNoteStart;
        private int _spikeLabels;
        private float _splitWidth;
        private float _axisMax;               // scale the axis numbers were last written for

        private const float ScreenHeight = 1080f;
        // Tarkov's stance and stamina display takes the bottom 264 pixels on the left. Stay above it, with a little gap.
        private const float KeepClear = 276f;
        private const float OpenSeconds = 0.4f, CloseSeconds = 0.25f;
        private const int MaxCoreBars = 16;
        private static readonly Color Dim = new Color(1f, 1f, 1f, 0.12f);
        private static readonly Color Grey = new Color32(141, 143, 134, 255);

        /// <summary>Samples per graph: 60 seconds of FPS at two a second, 60 seconds of usage at one a second.</summary>
        public const int FpsSamples = 120, UsageSamples = 60;

        private GameObject _root;
        private Canvas _canvas;
        private RectTransform _panel;
        private CanvasGroup _group, _contentGroup;
        private RectMask2D _mask;
        private RectTransform _content;

        private float _open, _textScale;
        private bool _want, _clipped;
        private Vector2 _from = new Vector2(300f, 140f);

        private Image _icon;
        private TextMeshProUGUI _title, _limit, _fps, _raidAvg, _frame, _low1, _low01;
        private TextMeshProUGUI _cpu, _coreNote, _gpu, _gpuTemp, _vram, _ram;
        private readonly TextMeshProUGUI[] _vramParts = new TextMeshProUGUI[3], _ramParts = new TextMeshProUGUI[3];
        private readonly TextMeshProUGUI[] _axis = new TextMeshProUGUI[5], _spikes = new TextMeshProUGUI[2];
        private PlotGraphic _fpsPlot, _cpuPlot, _gpuPlot;
        private RectTransform _coreBox;
        private readonly RectTransform[] _coreTracks = new RectTransform[MaxCoreBars], _coreFills = new RectTransform[MaxCoreBars];
        private readonly TextMeshProUGUI[] _coreNames = new TextMeshProUGUI[MaxCoreBars];
        private int _coresLaidOut = -1;
        private RectTransform _vramGame, _vramOther, _ramGame, _ramOther;
        private Image _vramGameImage, _ramGameImage;
        private const float ColumnHeight = 720f, DriveRowHeight = 32f;
        private RectTransform _driveBox;
        private PlotGraphic _drivePlot;
        private TextMeshProUGUI _driveName, _driveTemp, _driveRead, _driveWrite;
        private bool _driveShown;
        private ScreenCorner _corner;
        private float _x, _y, _scale = 1f;
        private string _degrees = " °C";

        private readonly List<TMP_Text> _texts = new List<TMP_Text>();
        private readonly History _avg, _slow, _cpuHistory, _gpuHistory, _driveReads, _driveWrites;

        public bool IsBuilt => _root != null;
        public bool IsStyled { get; private set; }
        public bool IsOnScreen => IsStyled && (_want || _open > 0f);

        public LargeView(History avg, History slow, History cpu, History gpu, History driveReads, History driveWrites)
        {
            _avg = avg;
            _slow = slow;
            _cpuHistory = cpu;
            _gpuHistory = gpu;
            _driveReads = driveReads;
            _driveWrites = driveWrites;
        }

        #region Build

        public void Build(Transform owner, LargeLayout layout)
        {
            _layout = layout;
            bool column = layout == LargeLayout.SideColumn;
            _width = column ? 430f : 900f;
            _height = column ? ColumnHeight : 168f;
            _texts.Clear();
            _driveShown = false;
            _coresLaidOut = -1;
            _axisMax = 0f;
            _open = _textScale = 0f;
            IsStyled = false;

            _root = new GameObject("RaidOverlay_Large") { hideFlags = HideFlags.DontSave };
            _root.SetActive(false); // stays off until there is a font
            _root.transform.SetParent(owner, false);
            _canvas = _root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32000;
            _canvas.enabled = false;
            var scaler = _root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, ScreenHeight);
            scaler.matchWidthOrHeight = 1f;

            _panel = NewRect("Panel", _root.transform);
            _panel.gameObject.AddComponent<Image>().color = new Color(0.016f, 0.02f, 0.027f, 0.86f);
            _panel.GetComponent<Image>().raycastTarget = false;
            _mask = _panel.gameObject.AddComponent<RectMask2D>();
            _group = _panel.gameObject.AddComponent<CanvasGroup>();
            _group.interactable = _group.blocksRaycasts = false;
            _content = NewRect("Content", _panel);
            Place(_content, 0f, 0f, _width, _height);
            _contentGroup = _content.gameObject.AddComponent<CanvasGroup>();

            _cost = null;
            if (column) BuildColumn();
            else BuildBar();
            if (column) BuildCost();
            _driveBox.gameObject.SetActive(false); // until the drive answers
        }

        private void BuildColumn()
        {
            const float left = 20f, right = 410f, inner = right - left;

            Header(left, 25f, 30f, right, 18f);
            Rule(left, 48f, inner);

            // Frame rate
            Text(left, 71f, 90f, 15f, 0.68f).text = "FPS";
            _fps = Text(left, 111f, 100f, 68f);
            Shrink(_fps);
            _raidAvg = Stat("Raid avg", 128f, 65f);
            _frame = Stat("Frame", 277f, 65f);
            _low1 = Stat("1% low", 128f, 112f);
            _low01 = Stat("0.1% low", 277f, 112f);
            LineKey("Average", left, 162f, 14f, PlotGraphic.Green);
            LineKey("Slowest frame", 107f, 162f, 14f, PlotGraphic.Red);
            FpsPlot(new Rect(54f, 176f, 356f, 134f), 13f, 2);
            Rule(left, 338f, inner);

            // CPU
            _cpu = Heading("CPU", left, right, 359f, 16f, 22f);
            _cpuPlot = Plot(left, 375f, 185f, 54f, _cpuHistory, null);
            CoreBars(225f, 375f, 185f, 54f, named: true);
            Text(left, 440f, 100f, 14f, 0.68f).text = "Last 60 s";
            _coreNote = Text(150f, 440f, 260f, 14f, 0.68f, right: true);
            _coreNoteStart = "Each core, main thread ";
            Rule(left, 455f, inner);

            // GPU
            _gpu = Heading("GPU", left, right, 476f, 16f, 22f);
            _gpuTemp = Text(230f, 477f, 116f, 14f, 0.68f, right: true);
            _gpuPlot = Plot(left, 492f, inner, 50f, _gpuHistory, null);
            Rule(left, 552f, inner);

            // Memory
            _splitWidth = inner;
            _vram = Heading("VRAM", left, right, 573f, 16f, 22f);
            Split(left, 590f, 12f, 26f, 14f, 130f, 250f, out _vramGame, out _vramOther, out _vramGameImage, _vramParts);
            Rule(left, 632f, inner);
            _ram = Heading("RAM", left, right, 653f, 16f, 22f);
            Split(left, 670f, 12f, 26f, 14f, 130f, 250f, out _ramGame, out _ramOther, out _ramGameImage, _ramParts);

            // Drive, in a row the column grows by
            DriveBox();
            Box(left, 712f, inner, 1f, Dim, _driveBox);
            _driveName = Text(left, 734f, 70f, 16f, 0.9f, parent: _driveBox);
            Shrink(_driveName);
            DriveSpeeds(new Rect(96f, 721f, 118f, 23f), 224f, 118f);
            _driveTemp = Text(left, 733f, inner, 22f, right: true, parent: _driveBox);
        }

        /// <summary>The same content side by side. Narrow enough to stay left of Tarkov's extraction list.</summary>
        private void BuildBar()
        {
            const float left = 16f, right = 884f, cpu = 410f, gpu = 552f, memory = 648f;

            Header(left, 21f, 26f, right, 16f);
            _driveName = null;
            DriveBox();
            _driveTemp = Text(cpu, 21f, 128f, 14f, 0.68f, parent: _driveBox);
            Shrink(_driveTemp);
            DriveSpeeds(new Rect(gpu, 10f, 82f, 22f), memory, 118f);
            Rule(left, 41f, right - left);

            // Frame rate
            Text(left, 57f, 70f, 13f, 0.68f).text = "FPS";
            _fps = Text(left, 90f, 80f, 48f);
            Shrink(_fps);
            _raidAvg = StatRow("Raid avg", 57f);
            _low1 = StatRow("1% low", 80f);
            _low01 = StatRow("0.1% low", 103f);
            _frame = StatRow("Frame", 126f);
            LineKey("Average", 246f, 57f, 12f, PlotGraphic.Green);
            LineKey("Slowest", 326f, 57f, 12f, PlotGraphic.Red);
            FpsPlot(new Rect(246f, 68f, 150f, 72f), 12f, 1);

            // CPU and GPU
            _cpu = Heading("CPU", cpu, 538f, 57f, 14.5f, 17f);
            _cpuPlot = Plot(cpu, 68f, 128f, 36f, _cpuHistory, null);
            CoreBars(cpu, 111f, 128f, 29f, named: false);
            _coreNote = Text(cpu, 152f, 128f, 12f, 0.68f);
            _coreNoteStart = "Main thread ";
            _gpu = Heading("GPU", gpu, 634f, 57f, 14.5f, 17f);
            _gpuPlot = Plot(gpu, 68f, 82f, 72f, _gpuHistory, null);
            _gpuTemp = Text(gpu, 152f, 82f, 12f, 0.68f);

            // Memory. The keys have just enough room for a PC with 128 GB.
            _splitWidth = right - memory;
            _vram = Heading("VRAM", memory, right, 57f, 14.5f, 16f);
            Split(memory, 68f, 8f, 19f, 12f, 88f, 165f, out _vramGame, out _vramOther, out _vramGameImage, _vramParts);
            _ram = Heading("RAM", memory, right, 112f, 14.5f, 16f);
            Split(memory, 123f, 8f, 19f, 12f, 88f, 165f, out _ramGame, out _ramOther, out _ramGameImage, _ramParts);
        }

        private void Header(float left, float y, float iconSize, float right, float size)
        {
            _icon = Box(left, y - iconSize * 0.5f, iconSize, iconSize, Color.white);
            _icon.preserveAspect = true;
            _title = Text(left + iconSize + 12f, y, _layout == LargeLayout.SideColumn ? 240f : 346f, size);
            Shrink(_title);
            _limit = Text(right - 110f, y, 110f, 16f, right: true);
        }

        /// <summary>Holds everything about the drive, so it can be left out as one.</summary>
        private void DriveBox()
        {
            _driveBox = NewRect("Drive", _content);
            Place(_driveBox, 0f, 0f, _width, _height);
        }

        /// <summary>A tiny graph with the two speeds beside it, one above the other.</summary>
        private void DriveSpeeds(Rect graph, float keys, float keysWidth)
        {
            _drivePlot = Plot(graph.x, graph.y, graph.width, graph.height, _driveReads, _driveWrites, _driveBox);
            _drivePlot.SecondColor = Grey;
            _driveRead = BoxKey(keys, graph.y + graph.height * 0.5f - 7.5f, keysWidth, 12f, PlotGraphic.Green, _driveBox);
            _driveWrite = BoxKey(keys, graph.y + graph.height * 0.5f + 7.5f, keysWidth, 12f, Grey, _driveBox);
        }

        private void FpsPlot(Rect area, float labelSize, int spikeLabels)
        {
            _plotArea = area;
            _spikeLabels = spikeLabels;
            _fpsPlot = Plot(area.x, area.y, area.width, area.height, _avg, _slow);
            for (int i = 0; i < _axis.Length; i++)
                _axis[i] = Text(area.x - 40f, area.yMax, 32f, labelSize, 0.55f, right: true);
            for (int i = 0; i < _spikes.Length; i++) _spikes[i] = Text(0f, 0f, 60f, labelSize);
            float y = area.yMax + labelSize;
            Text(area.x, y, 100f, labelSize, 0.55f).text = "60 s ago";
            Text(area.xMax - 60f, y, 60f, labelSize, 0.55f, right: true).text = "now";
        }

        private void CoreBars(float x, float y, float w, float h, bool named)
        {
            _coreWidth = w;
            _coreHeight = h;
            _nameCores = named;
            _coreBox = NewRect("Cores", _content);
            Place(_coreBox, x, y, w, h);
            for (int i = 0; i < MaxCoreBars; i++)
            {
                Image track = Box(0f, 0f, 5f, h, Dim, _coreBox);
                _coreTracks[i] = track.rectTransform;
                _coreFills[i] = Fill(track.rectTransform, PlotGraphic.Green, vertical: true).rectTransform;
                _coreNames[i] = Text(0f, h - 6f, 20f, 12f, 0.55f, parent: _coreBox);
                _coreNames[i].alignment = TextAlignmentOptions.Capline;
                track.gameObject.SetActive(false);
                _coreNames[i].gameObject.SetActive(false);
            }
        }

        private static RectTransform NewRect(string name, Transform parent)
        {
            var rect = new GameObject(name).AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            return rect;
        }

        private static void Place(RectTransform r, float x, float y, float w, float h)
        {
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(x, -y);
            r.sizeDelta = new Vector2(w, h);
        }

        private Image Box(float x, float y, float w, float h, Color color, Transform parent = null)
        {
            RectTransform r = NewRect("Box", parent ?? _content);
            Place(r, x, y, w, h);
            var image = r.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        private static Image Fill(RectTransform track, Color color, bool vertical)
        {
            RectTransform r = NewRect("Fill", track);
            r.anchorMin = Vector2.zero;
            r.anchorMax = vertical ? new Vector2(1f, 0f) : new Vector2(0f, 1f);
            r.sizeDelta = Vector2.zero;
            var image = r.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        /// <summary>One line of text, centred on y by its capital letters.</summary>
        private TextMeshProUGUI Text(float x, float y, float w, float size, float alpha = 1f, bool right = false, Transform parent = null)
        {
            RectTransform r = NewRect("Text", parent ?? _content);
            Place(r, x, y - size * 0.5f, w, size);
            var t = r.gameObject.AddComponent<TextMeshProUGUI>();
            t.raycastTarget = false;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Overflow;
            t.alignment = right ? TextAlignmentOptions.CaplineRight : TextAlignmentOptions.CaplineLeft;
            t.fontSize = size;
            t.alpha = alpha;
            t.text = "";
            t.isTextObjectScaleStatic = true;
            _texts.Add(t);
            return t;
        }

        /// <summary>Lets long text get smaller instead of running into its neighbour.</summary>
        private static void Shrink(TextMeshProUGUI t)
        {
            t.enableAutoSizing = true;
            t.fontSizeMax = t.fontSize;
            t.fontSizeMin = t.fontSize * 0.5f;
            // Auto-size also looks at height, so leave plenty: only the width should matter.
            RectTransform r = t.rectTransform;
            r.anchoredPosition += new Vector2(0f, t.fontSize * 0.5f);
            r.sizeDelta = new Vector2(r.sizeDelta.x, t.fontSize * 2f);
        }

        private void Rule(float x, float y, float w) => Box(x, y, w, 1f, Dim);

        private TextMeshProUGUI Heading(string name, float left, float right, float y, float nameSize, float valueSize)
        {
            Text(left, y + 1f, 100f, nameSize, 0.9f).text = name;
            return Text(left, y, right - left, valueSize, right: true);
        }

        /// <summary>Name above its number, for the column.</summary>
        private TextMeshProUGUI Stat(string name, float x, float y)
        {
            Text(x, y, 130f, 15f, 0.68f).text = name;
            return Text(x, y + 22f, 130f, 22f);
        }

        /// <summary>Name beside its number, for the bar.</summary>
        private TextMeshProUGUI StatRow(string name, float y)
        {
            Text(106f, y, 70f, 13f, 0.68f).text = name;
            TextMeshProUGUI value = Text(151f, y, 53f, 13.5f, right: true);
            Shrink(value);
            return value;
        }

        private void LineKey(string name, float x, float y, float size, Color color)
        {
            Box(x, y - 1.5f, 14f, 3f, color);
            Text(x + 20f, y, 110f, size, 0.68f).text = name;
        }

        private TextMeshProUGUI BoxKey(float x, float y, float w, float size, Color color, Transform parent = null)
        {
            float side = Mathf.Ceil(size * 0.7f);
            Box(x, y - side * 0.5f, side, side, color, parent);
            float gap = side * 0.5f;
            TextMeshProUGUI text = Text(x + side + gap, y, w - side - gap, size, 0.68f, parent: parent);
            Shrink(text);
            return text;
        }

        private PlotGraphic Plot(float x, float y, float w, float h, History main, History second, Transform parent = null)
        {
            RectTransform r = NewRect("Plot", parent ?? _content);
            Place(r, x, y, w, h);
            return new PlotGraphic(r, w, h, main, second);
        }

        private void Split(float x, float y, float height, float keyOffset, float keySize, float secondKey, float thirdKey,
                           out RectTransform game, out RectTransform other, out Image gameImage, TextMeshProUGUI[] parts)
        {
            RectTransform track = Box(x, y, _splitWidth, height, Dim).rectTransform;
            other = Fill(track, Grey, vertical: false).rectTransform;
            gameImage = Fill(track, PlotGraphic.Green, vertical: false);
            game = gameImage.rectTransform;
            parts[0] = BoxKey(x, y + keyOffset, secondKey - 4f, keySize, PlotGraphic.Green);
            parts[1] = BoxKey(x + secondKey, y + keyOffset, thirdKey - secondKey - 4f, keySize, Grey);
            parts[2] = BoxKey(x + thirdKey, y + keyOffset, _splitWidth - thirdKey, keySize, new Color(1f, 1f, 1f, 0.2f));
        }

        #endregion

        /// <summary>Takes the font and text colour the small overlay copied from Tarkov.</summary>
        public void ApplyStyle(ToastOverlay source)
        {
            if (_root == null || source.Font == null) return;
            Color c = source.TextColor;
            foreach (var t in _texts)
            {
                t.font = source.Font;
                t.fontSharedMaterial = source.FontMaterial;
                t.color = new Color(c.r, c.g, c.b, t.alpha);
            }
            _degrees = source.Font.HasCharacter('°', true) ? " °C" : " C";
            IsStyled = true;
            _root.SetActive(true);
        }

        public void SetPlacement(ScreenCorner corner, float x, float y, float scale)
        {
            _corner = corner;
            _x = x;
            _y = y;
            _scale = scale;
            if (_panel == null) return;
            scale = Mathf.Clamp(scale, 0.5f, 3f);
            if (_layout == LargeLayout.TopCenter)
            {
                // Always in the middle at the top. The corner and side distance are for the other sizes.
                scale = Mathf.Min(scale, 1.5f);
                _panel.anchorMin = _panel.anchorMax = _panel.pivot = new Vector2(0.5f, 1f);
                _panel.anchoredPosition = new Vector2(0f, -Mathf.Clamp(y, 0f, ScreenHeight - _height * scale));
                _panel.localScale = new Vector3(scale, scale, 1f);
                return;
            }

            bool right = corner == ScreenCorner.TopRight || corner == ScreenCorner.BottomRight;
            bool bottom = corner == ScreenCorner.BottomLeft || corner == ScreenCorner.BottomRight;
            // Whatever the settings say, never cover the display in the bottom left or run off the screen.
            float room = right ? ScreenHeight : ScreenHeight - KeepClear;
            scale = Mathf.Min(scale, room / _height);
            float lowest = bottom && !right ? KeepClear : 0f;
            y = Mathf.Clamp(y, lowest, lowest + room - _height * scale);
            _panel.anchorMin = _panel.anchorMax = _panel.pivot = new Vector2(right ? 1f : 0f, bottom ? 0f : 1f);
            _panel.anchoredPosition = new Vector2(right ? -x : x, bottom ? y : -y);
            _panel.localScale = new Vector3(scale, scale, 1f);
            PlaceCost();
        }

        /// <summary>Opens or closes it. from is the size of the small overlay it grows out of.</summary>
        public void SetVisible(bool visible, Vector2 from)
        {
            _want = visible;
            if (from.x > 1f && from.y > 1f) _from = new Vector2(Mathf.Min(from.x, _width), Mathf.Min(from.y, _height));
            if (visible && IsStyled) _canvas.enabled = true;
            Animate();
        }

        /// <summary>Returns true on the frame it finishes closing.</summary>
        public bool Tick(float dt)
        {
            if (!IsStyled) return false;
            if (_canvas.enabled) StaticText.Follow(_texts, ref _textScale);
            float target = _want ? 1f : 0f;
            if (_open == target) return false;
            _open = Mathf.MoveTowards(_open, target, dt / (_want ? OpenSeconds : CloseSeconds));
            _canvas.enabled = true;
            Animate();
            if (_open > 0f || _want) return false;
            _canvas.enabled = false;
            return true;
        }

        /// <summary>Closes at once, for when the other layout takes over.</summary>
        public void Close()
        {
            _want = false;
            _open = 0f;
            if (_canvas != null) _canvas.enabled = false;
            Animate();
        }

        private void Animate()
        {
            if (_panel == null) return;
            float e = _want ? 1f - Mathf.Pow(1f - _open, 3f) : _open * _open * (3f - 2f * _open);
            _panel.sizeDelta = Vector2.Lerp(_from, new Vector2(_width, _height), e);
            _group.alpha = Mathf.Clamp01(_open * 4f);
            _contentGroup.alpha = Mathf.Clamp01(e * 1.6f - 0.4f);
            if (_cost != null) _costGroup.alpha = _contentGroup.alpha;
            bool moving = _open < 1f; // clip only while it moves
            _mask.enabled = moving;
            // The graphs aren't regular UI elements, so the mask doesn't reach them.
            if (moving) ClipPlots();
            else if (_clipped) UnclipPlots();
        }

        private void ClipPlots()
        {
            if (!_canvas.enabled) return;
            _clipped = true;
            Rect r = _panel.rect;
            Transform canvas = _canvas.transform;
            Vector3 min = canvas.InverseTransformPoint(_panel.TransformPoint(new Vector3(r.xMin, r.yMin, 0f)));
            Vector3 max = canvas.InverseTransformPoint(_panel.TransformPoint(new Vector3(r.xMax, r.yMax, 0f)));
            var area = new Rect(min.x, min.y, max.x - min.x, max.y - min.y);
            _fpsPlot.Clip(area);
            _cpuPlot.Clip(area);
            _gpuPlot.Clip(area);
            _drivePlot.Clip(area);
        }

        private void UnclipPlots()
        {
            _clipped = false;
            _fpsPlot.Unclip();
            _cpuPlot.Unclip();
            _gpuPlot.Unclip();
            _drivePlot.Unclip();
        }

        #region Refresh

        /// <summary>The fast part: FPS numbers and graph, twice a second.</summary>
        public void RefreshFrames(LargeViewData d)
        {
            if (!IsStyled) return;
            Set(_title, d.Title);
            Set(_limit, d.Limit == Limit.Gpu ? "GPU limited" : d.Limit == Limit.Cpu ? "CPU limited" : "");
            Set(_fps, Mathf.RoundToInt(d.Fps).ToString());
            Set(_frame, d.FrameMs.ToString(d.FrameMs < 99.95f ? "F1" : "F0") + " ms");
            Set(_low1, Whole(d.OnePercentLow));
            Set(_low01, Whole(d.PointOnePercentLow));
            Set(_raidAvg, Whole(d.RaidAvgFps));
            if (_icon.sprite != d.Icon) _icon.sprite = d.Icon;
            _icon.color = d.IconColor;
            _icon.enabled = d.Icon != null;

            // The axis only changes with the scale.
            // Guide lines every 30 FPS, or 60, 90... for fast machines, with a little headroom.
            float top = Mathf.Max(60f, _avg.Max() * 1.05f);
            float step = 30f * Mathf.Ceil(top / 120f);
            float max = step * Mathf.Ceil(top / step);
            _fpsPlot.Refresh(max, step);
            if (max != _axisMax) for (int i = 0; i < _axis.Length; i++)
            {
                float value = i * step;
                bool show = value <= max + 0.01f;
                Set(_axis[i], show ? value.ToString("F0") : "");
                if (show) MoveY(_axis[i], _plotArea.yMax - value / max * _plotArea.height);
            }
            _axisMax = max;
            PlaceSpikes(max);
        }

        /// <summary>Writes the time next to the two worst dips on the graph, if they are bad enough to feel.</summary>
        private void PlaceSpikes(float max)
        {
            int first = -1;
            for (int s = 0; s < _spikeLabels; s++)
            {
                int worst = -1;
                for (int i = 0; i < _slow.Count; i++)
                {
                    if (_slow[i] <= 0f || _slow[i] > 1000f / 30f || _slow[i] > _avg[i] * 0.6f) continue;
                    if (first >= 0 && Mathf.Abs(i - first) < 24) continue; // too close to fit a second label
                    if (worst < 0 || _slow[i] < _slow[worst]) worst = i;
                }
                if (worst < 0) { Set(_spikes[s], ""); continue; }
                if (s == 0) first = worst;

                float x = _plotArea.xMax - (_slow.Count - 1 - worst) * _plotArea.width / (FpsSamples - 1f);
                bool flip = x > _plotArea.xMax - 52f;
                _spikes[s].alignment = flip ? TextAlignmentOptions.CaplineRight : TextAlignmentOptions.CaplineLeft;
                RectTransform r = _spikes[s].rectTransform;
                r.anchoredPosition = new Vector2(flip ? x - 68f : x + 8f, r.anchoredPosition.y);
                MoveY(_spikes[s], Mathf.Min(_plotArea.yMax - 8f, _plotArea.yMax - _slow[worst] / max * _plotArea.height));
                Set(_spikes[s], (1000f / _slow[worst]).ToString("F0") + " ms");
            }
        }

        /// <summary>The slow part: usage and memory, once a second.</summary>
        public void RefreshSystem(LargeViewData d)
        {
            if (!IsStyled) return;
            SystemMonitor m = d.Monitor;
            Set(_cpu, Percent(m.CpuPercent));
            Set(_gpu, Percent(m.GpuPercent));
            Set(_gpuTemp, m.GpuTemperature >= 0f ? m.GpuTemperature.ToString("F0") + _degrees : "");
            Set(_coreNote, _coreNoteStart + Percent(m.MainThreadPercent));
            _cpuPlot.Refresh(100f, 50f);
            _gpuPlot.Refresh(100f, 50f);
            RefreshCores(m);
            RefreshDrive(m, d.ShowDrive && m.HasDrive);

            Memory(_vram, _vramParts, _vramGame, _vramOther, _vramGameImage, m.ProcessUsedMb, d.UsedVramMb, d.TotalVramMb, d.VramFull);
            Memory(_ram, _ramParts, _ramGame, _ramOther, _ramGameImage, m.ProcessRamMb, m.RamUsedMb, m.RamTotalMb, d.RamFull);
        }

        private void RefreshDrive(SystemMonitor m, bool show)
        {
            if (show != _driveShown)
            {
                _driveShown = show;
                _driveBox.gameObject.SetActive(show);
                if (_layout == LargeLayout.SideColumn)
                {
                    _height = ColumnHeight + (show ? DriveRowHeight : 0f);
                    SetPlacement(_corner, _x, _y, _scale);
                    Animate();
                }
            }
            if (!show) return;
            string degrees = m.DriveCelsius >= 0f ? m.DriveCelsius.ToString("F0") + _degrees : "";
            if (_driveName != null) Set(_driveName, m.DriveLabel);
            Set(_driveTemp, _driveName != null ? degrees : m.DriveLabel + "  " + degrees);
            Set(_driveRead, "Read " + Speed(m.DriveRead) + " MB/s");
            Set(_driveWrite, "Write " + Speed(m.DriveWrite) + " MB/s");
            // Follows the busiest moment, but never so closely that a quiet drive looks busy. No room for guide lines.
            float max = Mathf.Max(20f, Mathf.Max(_driveReads.Max(), _driveWrites.Max()) * 1.1f);
            _drivePlot.Refresh(max, max * 2f);
        }

        private void RefreshCores(SystemMonitor m)
        {
            int cores = m.CoreCount;
            if (cores == 0) return;
            // Up to 16 bars fit. With more cores, neighbours share a bar that shows the busier one.
            int perBar = (cores + MaxCoreBars - 1) / MaxCoreBars;
            int bars = (cores + perBar - 1) / perBar;
            if (cores != _coresLaidOut)
            {
                _coresLaidOut = cores;
                float gap = bars > 12 ? 3f : 5f, w = (_coreWidth - gap * (bars - 1)) / bars;
                for (int i = 0; i < MaxCoreBars; i++)
                {
                    bool on = i < bars, named = on && _nameCores && bars <= 12;
                    _coreTracks[i].gameObject.SetActive(on);
                    _coreNames[i].gameObject.SetActive(named);
                    if (!on) continue;
                    Place(_coreTracks[i], i * (w + gap), 0f, w, named ? _coreHeight - 16f : _coreHeight);
                    if (!named) continue;
                    RectTransform r = _coreNames[i].rectTransform;
                    r.anchoredPosition = new Vector2(i * (w + gap) + w * 0.5f - 10f, r.anchoredPosition.y);
                    _coreNames[i].text = (i + 1).ToString();
                }
            }
            for (int i = 0; i < bars; i++)
            {
                float busy = 0f;
                for (int c = i * perBar; c < Mathf.Min(cores, (i + 1) * perBar); c++) busy = Mathf.Max(busy, m.Cores[c]);
                _coreFills[i].anchorMax = new Vector2(1f, busy / 100f);
            }
        }

        private void Memory(TextMeshProUGUI value, TextMeshProUGUI[] parts, RectTransform game, RectTransform other,
                            Image gameImage, float gameMb, float usedMb, float totalMb, bool full)
        {
            if (totalMb <= 0f || usedMb <= 0f)
            {
                Set(value, "n/a");
                return;
            }
            gameMb = Mathf.Min(gameMb, usedMb); // Windows measures these a moment apart
            usedMb = Mathf.Min(usedMb, totalMb);
            float a = Mathf.Clamp01(gameMb / totalMb), b = Mathf.Clamp01(usedMb / totalMb);
            Set(value, Gb(usedMb) + " / " + Gb(totalMb) + " GB");
            Set(parts[0], "Tarkov " + Gb(gameMb));
            Set(parts[1], "Other " + Gb(usedMb - gameMb));
            Set(parts[2], "Free " + Gb(totalMb - usedMb));
            game.anchorMax = new Vector2(a, 1f);
            other.anchorMin = new Vector2(Mathf.Min(b, a + 2f / _splitWidth), 0f); // small gap between the two
            other.anchorMax = new Vector2(b, 1f);
            gameImage.color = full ? PlotGraphic.Red : PlotGraphic.Green;
        }

        private static void Set(TextMeshProUGUI t, string s)
        {
            if (t.text != s) t.text = s;
        }

        private static void MoveY(TextMeshProUGUI t, float y)
        {
            RectTransform r = t.rectTransform;
            r.anchoredPosition = new Vector2(r.anchoredPosition.x, -(y - r.sizeDelta.y * 0.5f));
        }

        private static string Whole(float v) => v > 0f ? Mathf.RoundToInt(v).ToString() : "-";
        private static string Percent(float v) => v >= 0f ? v.ToString("F0") + "%" : "n/a";
        private static string Speed(float mb) => mb < 0f ? "-" : mb.ToString(mb > 0.05f && mb < 9.95f ? "F1" : "F0");
        private static string Gb(float mb) => (mb / 1024f).ToString("F1");

        #endregion

        public void Destroy()
        {
            _fpsPlot?.Destroy();
            _cpuPlot?.Destroy();
            _gpuPlot?.Destroy();
            _drivePlot?.Destroy();
            _fpsPlot = _cpuPlot = _gpuPlot = _drivePlot = null;
            if (_root != null) Object.Destroy(_root);
            _root = null;
        }
    }
}

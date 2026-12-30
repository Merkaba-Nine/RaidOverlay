using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace RaidOverlay
{
    /// <summary>The panel beside the side column that shows what each mod costs. Opened by its own hotkey.</summary>
    internal sealed partial class LargeView
    {
        private const float CostWidth = 300f, CostGap = 8f, CostRow = 37f, CostRowsTop = 148f, CostFoot = 80f;
        private const int CostRows = 8;

        private RectTransform _cost, _costTable, _costFoot, _costShare;
        private CanvasGroup _costGroup;
        private TextMeshProUGUI _costTotal, _costMods, _costRest, _costNote, _costMessage;
        private readonly RectTransform[] _costRows = new RectTransform[CostRows], _costBars = new RectTransform[CostRows];
        private readonly TextMeshProUGUI[] _costNames = new TextMeshProUGUI[CostRows], _costAverages = new TextMeshProUGUI[CostRows], _costWorsts = new TextMeshProUGUI[CostRows];
        private bool _costWanted;
        private float _costHeight;

        private void BuildCost()
        {
            const float left = 16f, right = 284f, inner = right - left;

            _cost = NewRect("Mod Cost", _root.transform);
            var back = _cost.gameObject.AddComponent<Image>();
            back.color = _panel.GetComponent<Image>().color;
            back.raycastTarget = false;
            _costGroup = _cost.gameObject.AddComponent<CanvasGroup>();
            _costGroup.interactable = _costGroup.blocksRaycasts = false;

            Text(left, 26f, 180f, 16f, 0.9f, parent: _cost).text = "Mod cost per frame";
            _costTotal = Text(left, 25f, inner, 22f, right: true, parent: _cost);
            Box(left, 48f, inner, 1f, Dim, _cost);
            _costMessage = Text(left, 72f, inner, 14f, 0.68f, parent: _cost);
            Shrink(_costMessage);

            _costTable = NewRect("Table", _cost);
            Place(_costTable, 0f, 0f, CostWidth, CostRowsTop);
            // The whole frame is grey, with the mods' share in green on top.
            RectTransform frame = Box(left, 62f, inner, 12f, Grey, _costTable).rectTransform;
            _costShare = Fill(frame, PlotGraphic.Green, vertical: false).rectTransform;
            _costMods = BoxKey(left, 90f, 92f, 14f, PlotGraphic.Green, _costTable);
            _costRest = BoxKey(left + 96f, 90f, inner - 96f, 14f, Grey, _costTable);
            Box(left, 108f, inner, 1f, Dim, _costTable);
            Text(left, 124f, 80f, 13f, 0.55f, parent: _costTable).text = "Mod";
            Text(116f, 124f, 80f, 13f, 0.55f, right: true, parent: _costTable).text = "Average";
            Text(204f, 124f, 80f, 13f, 0.55f, right: true, parent: _costTable).text = "Worst 60 s";

            for (int i = 0; i < CostRows; i++)
            {
                RectTransform row = _costRows[i] = NewRect("Row", _costTable);
                Place(row, 0f, CostRowsTop + i * CostRow - 18f, CostWidth, CostRow);
                _costNames[i] = Text(left, 18f, 124f, 16f, 0.9f, parent: row);
                Shrink(_costNames[i]);
                _costAverages[i] = Text(140f, 18f, 56f, 17f, right: true, parent: row);
                _costWorsts[i] = Text(214f, 18f, 70f, 17f, right: true, parent: row);
                _costBars[i] = Fill(Box(left, 31f, inner, 6f, Dim, row).rectTransform, PlotGraphic.Green, vertical: false).rectTransform;
            }

            _costFoot = NewRect("Foot", _costTable);
            Box(left, 0f, inner, 1f, Dim, _costFoot);
            _costNote = Text(left, 18f, inner, 13f, 0.68f, parent: _costFoot);
            Shrink(_costNote);
            Text(left, 38f, inner, 13f, 0.68f, parent: _costFoot).text = "Measured mod code only, without";
            Text(left, 56f, inner, 13f, 0.68f, parent: _costFoot).text = "extra game work or GPU cost.";

            _costWanted = false;
            _cost.gameObject.SetActive(false);
            ShowMessage("Starting");
        }

        public void ShowModCost(bool on)
        {
            _costWanted = on;
            if (_cost == null) return;
            _cost.gameObject.SetActive(on);
            PlaceCost();
        }

        private void ShowMessage(string message)
        {
            Set(_costMessage, message);
            Set(_costTotal, "");
            _costTable.gameObject.SetActive(false);
            _costHeight = 94f;
            PlaceCost();
        }

        public void RefreshModCost(ModCostFeed feed)
        {
            if (!IsStyled || _cost == null || !_costWanted) return;
            if (feed.Message.Length > 0)
            {
                ShowMessage(feed.Message);
                return;
            }

            Set(_costMessage, "");
            _costTable.gameObject.SetActive(true);
            Set(_costTotal, feed.TotalMs.ToString("F1") + " ms");
            Set(_costMods, "Mods " + feed.TotalMs.ToString("F1"));
            Set(_costRest, "Rest of frame " + Mathf.Max(0f, feed.FrameMs - feed.TotalMs).ToString("F1"));
            _costShare.anchorMax = new Vector2(Mathf.Clamp01(feed.TotalMs / Mathf.Max(0.001f, feed.FrameMs)), 1f);

            // When they don't all fit, the last row adds up the smallest.
            int count = feed.Mods.Count, named = count > CostRows ? CostRows - 1 : count;
            feed.KeepPinnedNamed(named);
            float others = 0f;
            for (int i = named; i < count; i++) others += feed.Mods[i].Average;
            float full = others;
            for (int i = 0; i < named; i++) full = Mathf.Max(full, feed.Mods[i].Average);
            // Steps of 1, 2, 4, 8 ms, so the bars don't keep changing their scale.
            float scale = 1f;
            while (scale < full) scale *= 2f;

            int rows = Mathf.Min(count, CostRows);
            for (int i = 0; i < CostRows; i++)
            {
                _costRows[i].gameObject.SetActive(i < rows);
                if (i >= rows) continue;
                bool rest = i >= named;
                float average = rest ? others : feed.Mods[i].Average;
                Set(_costNames[i], rest ? "Others (" + (count - named) + ")" : feed.Mods[i].Name);
                Set(_costAverages[i], average.ToString("F2"));
                Set(_costWorsts[i], rest ? "" : feed.Mods[i].Worst.ToString("F1"));
                _costBars[i].anchorMax = new Vector2(Mathf.Clamp01(average / scale), 1f);
            }
            Set(_costNote, "Milliseconds. Recorder itself " + feed.OverheadMs.ToString("F2") + ".");
            float foot = CostRowsTop + rows * CostRow - 4f;
            Place(_costFoot, 0f, foot, CostWidth, CostFoot);
            _costHeight = foot + CostFoot;
            PlaceCost();
        }

        /// <summary>Next to the column, on the side that has room.</summary>
        private void PlaceCost()
        {
            if (_cost == null) return;
            float scale = _panel.localScale.x, step = (_width + CostGap) * scale, wide = CostWidth * scale;
            float screen = Screen.height > 0 ? ScreenHeight * Screen.width / Screen.height : 1920f;
            Vector2 at = _panel.anchoredPosition;
            bool right = _panel.pivot.x > 0.5f;
            float edge = right ? -at.x : at.x; // distance from the side the column hangs on
            float x = edge + step + wide <= screen || edge < wide + CostGap * scale ? edge + step : edge - wide - CostGap * scale;
            _cost.anchorMin = _panel.anchorMin;
            _cost.anchorMax = _panel.anchorMax;
            _cost.pivot = _panel.pivot;
            _cost.anchoredPosition = new Vector2(right ? -x : x, at.y);
            _cost.sizeDelta = new Vector2(CostWidth, _costHeight);
            _cost.localScale = _panel.localScale;
        }
    }
}

using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace RaidOverlay
{
    /// <summary>
    /// TextMeshPro normally checks the size of every text on every frame, even hidden ones, to keep them sharp.
    /// The overlay's texts opt out of that, and are redrawn here when the overlay's scale or the resolution changes.
    /// </summary>
    internal static class StaticText
    {
        public static void Follow(List<TMP_Text> texts, ref float lastScale)
        {
            if (texts.Count == 0) return;
            float scale = texts[0].rectTransform.lossyScale.y;
            if (Mathf.Abs(scale - lastScale) < 0.0001f) return;
            lastScale = scale;
            foreach (TMP_Text t in texts) t.SetAllDirty();
        }
    }
}

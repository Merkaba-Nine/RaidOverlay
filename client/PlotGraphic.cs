using UnityEngine;
using UnityEngine.UI;

namespace RaidOverlay
{
    /// <summary>A fixed-length history of samples. The newest is always on the right. Below 0 means nothing was measured.</summary>
    internal sealed class History
    {
        private readonly float[] _values;
        private int _head;
        public int Count { get; private set; }
        public int Capacity => _values.Length;

        public History(int capacity) { _values = new float[capacity]; }

        public void Push(float v)
        {
            _values[_head] = v;
            _head = (_head + 1) % _values.Length;
            if (Count < _values.Length) Count++;
        }

        /// <summary>Leaves a gap for time that wasn't measured.</summary>
        public void Skip(int samples)
        {
            for (int i = Mathf.Min(samples, _values.Length); i > 0; i--) Push(-1f);
        }

        /// <summary>Copies the samples, oldest first, and returns how many there are.</summary>
        public int CopyTo(float[] target)
        {
            int first = (_head - Count + _values.Length) % _values.Length, tail = Mathf.Min(Count, _values.Length - first);
            System.Array.Copy(_values, first, target, 0, tail);
            System.Array.Copy(_values, 0, target, tail, Count - tail);
            return Count;
        }

        /// <summary>0 is the oldest sample kept.</summary>
        public float this[int i] => _values[(_head - Count + i + _values.Length) % _values.Length];

        public float Max()
        {
            float max = 0f;
            for (int i = 0; i < Count; i++) if (_values[i] > max) max = _values[i]; // filled from the start, so order doesn't matter
            return max;
        }
    }

    /// <summary>
    /// Draws a filled line, an optional second line and faint guide lines as one small mesh.
    /// Sharp at any resolution, and only rebuilt when Refresh is called.
    /// </summary>
    internal sealed class PlotGraphic : MaskableGraphic
    {
        public static readonly Color32 Green = new Color32(102, 192, 47, 255);
        public static readonly Color32 Red = new Color32(222, 62, 50, 255);
        private static readonly Color32 Fill = new Color32(102, 192, 47, 41);
        private static readonly Color32 Guide = new Color32(255, 255, 255, 25);
        private static readonly Color32 Base = new Color32(255, 255, 255, 64);

        private History _main, _second;
        /// <summary>Colour of the second line.</summary>
        public Color32 SecondColor = Red;
        private float _max = 100f, _guideStep = 50f;
        private float[] _values;

        public void Bind(History main, History second)
        {
            _main = main;
            _second = second;
            _values = new float[main.Capacity];
        }

        public void Refresh(float max, float guideStep)
        {
            _max = Mathf.Max(1f, max);
            _guideStep = Mathf.Max(1f, guideStep);
            SetVerticesDirty();
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            Rect r = GetPixelAdjustedRect();
            for (float g = _guideStep; g <= _max + 0.01f; g += _guideStep)
                Box(vh, r.xMin, r.yMin + g / _max * r.height, r.width, 1f, Guide);

            Line(vh, r, _main, Fill, 0f);
            Box(vh, r.xMin, r.yMin, r.width, 1f, Base);
            Line(vh, r, _second, SecondColor, 1f);
            Line(vh, r, _main, Green, 1.15f);
        }

        /// <summary>
        /// Draws the area under the samples if half is 0, otherwise a line that thick to each side.
        /// Each piece of a line has a solid middle and edges that fade out, which keeps it smooth.
        /// </summary>
        private void Line(VertexHelper vh, Rect r, History h, Color32 c, float half)
        {
            if (h == null || h.Count < 2) return;
            int n = h.CopyTo(_values);
            float step = r.width / (h.Capacity - 1f), x0 = r.xMax - (n - 1) * step;
            float bottom = r.yMin, scale = r.height / _max, height = r.height;
            var clear = new Color32(c.r, c.g, c.b, 0);
            const float fade = 0.8f;
            float inner = half - fade * 0.5f, outer = half + fade * 0.5f;
            int v = vh.currentVertCount;
            for (int i = 1; i < n; i++)
            {
                float va = _values[i - 1], vb = _values[i];
                if (va < 0f || vb < 0f) continue; // a gap
                float xa = x0 + (i - 1) * step, xb = x0 + i * step;
                float ya = bottom + Mathf.Min(va * scale, height), yb = bottom + Mathf.Min(vb * scale, height);
                if (half <= 0f)
                {
                    Vert(vh, xa, bottom, c);
                    Vert(vh, xa, ya, c);
                    Vert(vh, xb, yb, c);
                    Vert(vh, xb, bottom, c);
                    vh.AddTriangle(v, v + 1, v + 2);
                    vh.AddTriangle(v + 2, v + 3, v);
                    v += 4;
                    continue;
                }

                // Four points across each end: faded edge, solid, solid, faded edge.
                float dx = xb - xa, dy = yb - ya, length = Mathf.Sqrt(dx * dx + dy * dy);
                float nx = -dy / length, ny = dx / length;
                float ix = nx * inner, iy = ny * inner, ox = nx * outer, oy = ny * outer;
                Vert(vh, xa - ox, ya - oy, clear);
                Vert(vh, xa - ix, ya - iy, c);
                Vert(vh, xa + ix, ya + iy, c);
                Vert(vh, xa + ox, ya + oy, clear);
                Vert(vh, xb - ox, yb - oy, clear);
                Vert(vh, xb - ix, yb - iy, c);
                Vert(vh, xb + ix, yb + iy, c);
                Vert(vh, xb + ox, yb + oy, clear);
                for (int k = v; k < v + 3; k++)
                {
                    vh.AddTriangle(k, k + 1, k + 5);
                    vh.AddTriangle(k + 5, k + 4, k);
                }
                v += 8;
            }
        }

        private static void Vert(VertexHelper vh, float x, float y, Color32 c) => vh.AddVert(new Vector3(x, y), c, Vector4.zero);

        private static void Box(VertexHelper vh, float x, float y, float w, float h, Color32 c)
        {
            int i = vh.currentVertCount;
            Vert(vh, x, y, c);
            Vert(vh, x, y + h, c);
            Vert(vh, x + w, y + h, c);
            Vert(vh, x + w, y, c);
            vh.AddTriangle(i, i + 1, i + 2);
            vh.AddTriangle(i + 2, i + 3, i);
        }
    }
}

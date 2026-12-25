using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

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
            Array.Copy(_values, first, target, 0, tail);
            Array.Copy(_values, 0, target, tail, Count - tail);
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
    /// It hands its own mesh to Unity's CanvasRenderer, without a UI component of its own in the game, and writes the
    /// points straight into the game's memory, so a rebuild is a handful of calls instead of thousands.
    /// </summary>
    internal sealed unsafe class PlotGraphic
    {
        public static readonly Color32 Green = new Color32(102, 192, 47, 255);
        public static readonly Color32 Red = new Color32(222, 62, 50, 255);
        // Colours as the mesh stores them: red in the lowest byte, alpha in the highest.
        private const uint GreenLine = 0xFF2FC066, Fill = 0x292FC066, Guide = 0x19FFFFFF, Base = 0x40FFFFFF;
        private const int MaxGuides = 8;

        private readonly CanvasRenderer _renderer;
        private readonly History _main, _second;
        private readonly float _width, _height;
        private readonly float[] _values;
        private Mesh _mesh;
        /// <summary>Colour of the second line.</summary>
        public Color32 SecondColor = Red;
        private float _max = 100f, _guideStep = 50f;

        // Arrays that live in the game's memory, written through pointers.
        private readonly Il2CppStructArray<Vector3> _points;
        private readonly Il2CppStructArray<Color32> _colors;
        private readonly Il2CppStructArray<Vector4> _uvs; // all zero: the texture is plain white
        private readonly Il2CppStructArray<int> _indices;
        private float* _p;
        private uint* _c;
        private int* _i;
        private int _vertices, _corners;

        /// <summary>rect must have its pivot at the top left.</summary>
        public PlotGraphic(RectTransform rect, float width, float height, History main, History second)
        {
            _renderer = rect.gameObject.AddComponent<CanvasRenderer>();
            _width = width;
            _height = height;
            _main = main;
            _second = second;
            _values = new float[main.Capacity];

            // Per piece of graph: 4 points of fill and 8 per line. Per box: 4 points.
            int pieces = main.Capacity - 1, lines = second == null ? 1 : 2;
            int vertices = pieces * (4 + 8 * lines) + 4 * (MaxGuides + 1);
            int corners = pieces * (6 + 18 * lines) + 6 * (MaxGuides + 1);
            _points = new Il2CppStructArray<Vector3>(vertices);
            _colors = new Il2CppStructArray<Color32>(vertices);
            _uvs = new Il2CppStructArray<Vector4>(vertices);
            _indices = new Il2CppStructArray<int>(corners);
            _mesh = new Mesh { name = "RaidOverlay_Plot", hideFlags = HideFlags.HideAndDontSave };
            _mesh.MarkDynamic();
        }

        public void Refresh(float max, float guideStep)
        {
            if (_mesh == null) return;
            _max = Mathf.Max(1f, max);
            _guideStep = Mathf.Max(1f, guideStep);
            try
            {
                Draw();
                Upload();
            }
            catch (Exception ex)
            {
                // The numbers must go on without their graphs.
                Destroy();
                OverlayRunner.Plugin?.Log.LogWarning("A graph could not be drawn: " + ex);
            }
        }

        private void Draw()
        {
            _p = Data<Vector3, float>(_points);
            _c = Data<Color32, uint>(_colors);
            _i = Data<int, int>(_indices);
            _vertices = _corners = 0;

            float g = _guideStep;
            for (int n = 0; n < MaxGuides && g <= _max + 0.01f; n++, g += _guideStep)
                Box(0f, g / _max * _height - _height, _width, 1f, Guide);

            Line(_main, Fill, 0f);
            Box(0f, -_height, _width, 1f, Base);
            Line(_second, SecondColor.r | (uint)SecondColor.g << 8 | (uint)SecondColor.b << 16 | 0xFF000000, 1f);
            Line(_main, GreenLine, 1.15f);
        }

        /// <summary>Where the elements of a game array start: after its header of four pointers.</summary>
        private static T* Data<TItem, T>(Il2CppStructArray<TItem> array) where TItem : unmanaged where T : unmanaged
        {
            return (T*)(array.Pointer + 4 * IntPtr.Size);
        }

        private void Upload()
        {
            // Whole arrays, though only the first points are in use: Tarkov's copy of Unity has no shorter way in.
            _mesh.Clear(true);
            _mesh.vertices = _points;
            _mesh.colors32 = _colors;
            _mesh.SetUVs(0, _uvs);
            _mesh.SetIndices(_indices, 0, _corners, MeshTopology.Triangles, 0, false, 0);
            _mesh.bounds = new Bounds(new Vector3(_width * 0.5f, _height * -0.5f, 0f), new Vector3(_width, _height, 1f));

            if (_renderer.materialCount != 1)
            {
                _renderer.materialCount = 1;
                _renderer.SetMaterial(Canvas.GetDefaultCanvasMaterial(), 0);
                _renderer.SetTexture(Texture2D.whiteTexture);
            }
            _renderer.SetMesh(_mesh);
        }

        /// <summary>Shows only what is inside this area, in the canvas' own coordinates. Used while the view opens and closes.</summary>
        public void Clip(Rect area) => _renderer.EnableRectClipping(area);
        public void Unclip() => _renderer.DisableRectClipping();

        public void Destroy()
        {
            if (_mesh != null) UnityEngine.Object.Destroy(_mesh);
            _mesh = null;
        }

        /// <summary>
        /// Draws the area under the samples if half is 0, otherwise a line that thick to each side.
        /// Each piece of a line has a solid middle and edges that fade out, which keeps it smooth.
        /// </summary>
        private void Line(History h, uint color, float half)
        {
            if (h == null || h.Count < 2) return;
            int n = h.CopyTo(_values);
            float step = _width / (h.Capacity - 1f), x0 = _width - (n - 1) * step;
            float bottom = -_height, scale = _height / _max;
            uint clear = color & 0x00FFFFFF;
            const float fade = 0.8f;
            float inner = half - fade * 0.5f, outer = half + fade * 0.5f;
            for (int i = 1; i < n; i++)
            {
                float va = _values[i - 1], vb = _values[i];
                if (va < 0f || vb < 0f) continue; // a gap
                float xa = x0 + (i - 1) * step, xb = x0 + i * step;
                float ya = bottom + Mathf.Min(va * scale, _height), yb = bottom + Mathf.Min(vb * scale, _height);
                int v = _vertices;
                if (half <= 0f)
                {
                    Vert(xa, bottom, color);
                    Vert(xa, ya, color);
                    Vert(xb, yb, color);
                    Vert(xb, bottom, color);
                    Quad(v, v + 1, v + 2, v + 3);
                    continue;
                }

                // Four points across each end: faded edge, solid, solid, faded edge.
                float dx = xb - xa, dy = yb - ya, length = Mathf.Sqrt(dx * dx + dy * dy);
                float nx = -dy / length, ny = dx / length;
                float ix = nx * inner, iy = ny * inner, ox = nx * outer, oy = ny * outer;
                Vert(xa - ox, ya - oy, clear);
                Vert(xa - ix, ya - iy, color);
                Vert(xa + ix, ya + iy, color);
                Vert(xa + ox, ya + oy, clear);
                Vert(xb - ox, yb - oy, clear);
                Vert(xb - ix, yb - iy, color);
                Vert(xb + ix, yb + iy, color);
                Vert(xb + ox, yb + oy, clear);
                for (int k = v; k < v + 3; k++) Quad(k, k + 1, k + 5, k + 4);
            }
        }

        private void Vert(float x, float y, uint color)
        {
            float* p = _p + _vertices * 3;
            p[0] = x;
            p[1] = y;
            p[2] = 0f;
            _c[_vertices++] = color;
        }

        private void Quad(int a, int b, int c, int d)
        {
            int* i = _i + _corners;
            i[0] = i[5] = a;
            i[1] = b;
            i[2] = i[3] = c;
            i[4] = d;
            _corners += 6;
        }

        private void Box(float x, float y, float w, float h, uint color)
        {
            int v = _vertices;
            Vert(x, y, color);
            Vert(x, y + h, color);
            Vert(x + w, y + h, color);
            Vert(x + w, y, color);
            Quad(v, v + 1, v + 2, v + 3);
        }
    }
}

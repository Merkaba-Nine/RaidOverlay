using System;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace RaidOverlay
{
    /// <summary>
    /// A small Steam-overlay style FPS graph drawn into a tiny texture.
    /// Green line and soft fill = average FPS per sample, red line = worst frame in that sample.
    /// The texture is only redrawn when a new sample arrives (twice a second by default).
    /// </summary>
    internal sealed unsafe class FrameGraph
    {
        public const int Width = 240;
        public const int Height = 64;

        private static readonly Color32 Grid = new Color32(255, 255, 255, 22);
        private static readonly Color32 Green = new Color32(102, 192, 47, 255);
        private static readonly Color32 GreenFill = new Color32(102, 192, 47, 46);
        private static readonly Color32 Red = new Color32(222, 62, 50, 255);

        private readonly float[] _fps;
        private readonly float[] _low;
        private int _head;
        private int _count;
        private readonly Color32[] _pixels = new Color32[Width * Height];
        private readonly Il2CppStructArray<Color32> _upload = new Il2CppStructArray<Color32>(Width * Height); // lives in the game's memory

        public Texture2D Texture { get; }

        public FrameGraph(int samples)
        {
            if (samples < 2) samples = 2;
            _fps = new float[samples];
            _low = new float[samples];
            Texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                name = "RaidOverlay_FpsGraph",
                hideFlags = HideFlags.HideAndDontSave
            };
            Redraw();
        }

        public void Push(float avgFps, float worstFps)
        {
            _fps[_head] = avgFps;
            _low[_head] = worstFps;
            _head = (_head + 1) % _fps.Length;
            if (_count < _fps.Length) _count++;
        }

        /// <summary>Leaves a gap for time that wasn't measured.</summary>
        public void Skip(int samples)
        {
            for (int i = Mathf.Min(samples, _fps.Length); i > 0; i--) Push(-1f, -1f);
        }

        public void Redraw()
        {
            Array.Clear(_pixels, 0, _pixels.Length); // zero is transparent

            int n = _count;
            int cap = _fps.Length;

            // Vertical scale: highest recent FPS plus a little headroom, rounded up to 30 FPS steps.
            float max = 60f;
            for (int i = 0; i < n; i++) if (_fps[i] > max) max = _fps[i];
            max = Mathf.Ceil(max * 1.1f / 30f) * 30f;

            // Faint guide lines at 1/3 and 2/3 height.
            HLine(Height / 3, Grid);
            HLine(Height * 2 / 3, Grid);

            if (n >= 2)
            {
                int start = (_head - n + cap) % cap;
                float step = (Width - 1f) / (cap - 1f);
                float xOffset = (cap - n) * step; // newest sample always on the right edge

                int px = -1, pyFps = 0, pyLow = 0;
                for (int k = 0; k < n; k++)
                {
                    int s = (start + k) % cap;
                    int x = Mathf.RoundToInt(xOffset + k * step);
                    int yFps = ToY(_fps[s], max);
                    int yLow = ToY(_low[s], max);

                    if (px >= 0 && _fps[s] >= 0f && _fps[(s + cap - 1) % cap] >= 0f) // leave gaps blank
                    {
                        FillUnder(px, pyFps, x, yFps);
                        Line(px, pyLow, x, yLow, Red);
                        Line(px, pyFps, x, yFps, Green);
                    }
                    px = x; pyFps = yFps; pyLow = yLow;
                }
            }

            // The elements start after the array's header of four pointers.
            _pixels.CopyTo(new Span<Color32>((void*)(_upload.Pointer + 4 * IntPtr.Size), _upload.Length));
            Texture.SetPixels32(_upload);
            Texture.Apply(false, false);
        }

        private static int ToY(float fps, float max)
        {
            int y = Mathf.RoundToInt(fps / max * (Height - 3)) + 1;
            return y < 1 ? 1 : (y > Height - 2 ? Height - 2 : y);
        }

        private void HLine(int y, Color32 c)
        {
            int row = y * Width;
            for (int x = 0; x < Width; x += 2) _pixels[row + x] = c;
        }

        private void FillUnder(int x0, int y0, int x1, int y1)
        {
            for (int x = x0; x <= x1; x++)
            {
                float t = x1 == x0 ? 0f : (x - x0) / (float)(x1 - x0);
                int top = Mathf.RoundToInt(Mathf.Lerp(y0, y1, t));
                for (int y = 0; y < top; y++) _pixels[y * Width + x] = GreenFill;
            }
        }

        // Bresenham line, 2 px thick for readability once scaled.
        private void Line(int x0, int y0, int x1, int y1, Color32 c)
        {
            int dx = Mathf.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Mathf.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            while (true)
            {
                Plot(x0, y0, c);
                Plot(x0, y0 + 1, c);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        private void Plot(int x, int y, Color32 c)
        {
            if ((uint)x < Width && (uint)y < Height) _pixels[y * Width + x] = c;
        }

        public void Destroy()
        {
            if (Texture != null) UnityEngine.Object.Destroy(Texture);
        }
    }
}

using System;

namespace RaidOverlay
{
    /// <summary>
    /// The math the overlay needs, in plain .NET. In SPT 5.0 every call to Unity's own Mathf crosses into the game's
    /// native code, which adds up when drawing graphs. Inside this namespace, this one is used instead.
    /// </summary>
    internal static class Mathf
    {
        public static float Abs(float v) => Math.Abs(v);
        public static int Abs(int v) => Math.Abs(v);
        public static float Min(float a, float b) => a < b ? a : b;
        public static int Min(int a, int b) => a < b ? a : b;
        public static float Max(float a, float b) => a > b ? a : b;
        public static int Max(int a, int b) => a > b ? a : b;
        public static float Clamp(float v, float min, float max) => v < min ? min : v > max ? max : v;
        public static float Clamp01(float v) => Clamp(v, 0f, 1f);
        public static float Ceil(float v) => MathF.Ceiling(v);
        public static int CeilToInt(float v) => (int)MathF.Ceiling(v);
        public static int RoundToInt(float v) => (int)MathF.Round(v);
        public static float Pow(float v, float p) => MathF.Pow(v, p);
        public static float Sqrt(float v) => MathF.Sqrt(v);
        public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        public static float MoveTowards(float current, float target, float step)
        {
            return Math.Abs(target - current) <= step ? target : current + Math.Sign(target - current) * step;
        }
    }
}

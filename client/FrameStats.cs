using System;

namespace RaidOverlay
{
    /// <summary>
    /// Frame time tracking with no per-frame allocations.
    /// - A ring of recent frames for the overlay's FPS and 1% low.
    /// - A short window that becomes one graph sample (average FPS and worst frame).
    /// - A histogram for whole-raid stats, so a 40 minute raid costs the same as a 1 minute one.
    /// </summary>
    internal sealed class FrameStats
    {
        private const int RingSize = 1024;
        private readonly float[] _ring = new float[RingSize];
        private readonly float[] _slowest = new float[RingSize / 100 + 2]; // the slowest 1%, slowest first
        private int _ringIndex;
        private int _ringCount;

        private float _windowSum;
        private int _windowCount;
        private float _windowWorst;

        // Raid histogram: 0.1 ms bins up to 250 ms, last bin catches everything slower.
        private const float BinMs = 0.1f;
        private const int BinCount = 2500;
        private readonly int[] _raidBins = new int[BinCount];
        public long RaidFrames { get; private set; }
        public double RaidSeconds { get; private set; }

        // The last 8192 frames as a histogram, for the 0.1% low without sorting thousands of frames.
        private const int LongSize = 8192;
        private readonly short[] _long = new short[LongSize];
        private readonly int[] _longBins = new int[BinCount];
        private int _longIndex, _longCount;

        public float RollingAvgMs { get; private set; } = 16.7f;

        public void Add(float dt)
        {
            _ring[_ringIndex] = dt;
            _ringIndex = (_ringIndex + 1) % RingSize;
            if (_ringCount < RingSize) _ringCount++;

            if (_longCount == LongSize) _longBins[_long[_longIndex]]--;
            else _longCount++;
            int longBin = Bin(dt);
            _long[_longIndex] = (short)longBin;
            _longBins[longBin]++;
            _longIndex = (_longIndex + 1) % LongSize;

            _windowSum += dt;
            _windowCount++;
            if (dt > _windowWorst) _windowWorst = dt;
        }

        public void AddRaid(float dt)
        {
            _raidBins[Bin(dt)]++;
            RaidFrames++;
            RaidSeconds += dt;
            // Cheap running average, for spotting stutters.
            RollingAvgMs += (dt * 1000f - RollingAvgMs) * 0.05f;
        }

        private static int Bin(float dt)
        {
            int bin = (int)(dt * 1000f / BinMs);
            return bin >= BinCount ? BinCount - 1 : bin;
        }

        /// <summary>The slowest 1 in 1000 of recent frames, as FPS. 0 until there are enough frames.</summary>
        public float PointOnePercentLowFps() => _longCount < 1000 ? 0f : LowFps(_longBins, _longCount / 1000);

        /// <summary>Forgets the recent frames, for when the overlay comes back after a while.</summary>
        public void ResetRecent()
        {
            _ringIndex = _ringCount = 0;
        }

        /// <summary>Drops the graph sample in progress.</summary>
        public void ResetWindow()
        {
            _windowSum = _windowWorst = 0f;
            _windowCount = 0;
        }

        public void ResetRaid()
        {
            Array.Clear(_raidBins, 0, BinCount);
            RaidFrames = 0;
            RaidSeconds = 0;
        }

        /// <summary>Average FPS, frame time and 1% low over the recent ring.</summary>
        public void ComputeRecent(out float avgFps, out float avgMs, out float onePercentLowFps)
        {
            avgFps = avgMs = onePercentLowFps = 0f;
            int n = _ringCount;
            if (n == 0) return;

            // The 1% low only needs the slowest 1%, so keep those in order instead of sorting every frame.
            int keep = n - Math.Min((int)(n * 0.99f), n - 1), kept = 0;
            float sum = 0f;
            for (int i = 0; i < n; i++)
            {
                float v = _ring[i];
                sum += v;
                if (kept == keep && v <= _slowest[kept - 1]) continue;
                int at = kept < keep ? kept++ : kept - 1;
                while (at > 0 && _slowest[at - 1] < v)
                {
                    _slowest[at] = _slowest[at - 1];
                    at--;
                }
                _slowest[at] = v;
            }
            avgMs = sum / n * 1000f;
            avgFps = sum > 0f ? n / sum : 0f;
            float worst = _slowest[kept - 1];
            onePercentLowFps = worst > 0f ? 1f / worst : 0f;
        }

        /// <summary>Ends the current graph window. Returns false if no frames landed in it.</summary>
        public bool TakeWindow(out float avgFps, out float worstFps)
        {
            avgFps = worstFps = 0f;
            if (_windowCount == 0 || _windowSum <= 0f) return false;
            avgFps = _windowCount / _windowSum;
            worstFps = _windowWorst > 0f ? 1f / _windowWorst : avgFps;
            _windowSum = 0f;
            _windowCount = 0;
            _windowWorst = 0f;
            return true;
        }

        public float RaidAvgFps => RaidSeconds > 0 ? (float)(RaidFrames / RaidSeconds) : 0f;

        /// <summary>99th percentile frame time across the raid, as FPS.</summary>
        public float RaidOnePercentLowFps()
        {
            return RaidFrames == 0 ? 0f : LowFps(_raidBins, Math.Max(1, RaidFrames / 100));
        }

        private static float LowFps(int[] bins, long threshold)
        {
            long seen = 0;
            for (int b = BinCount - 1; b >= 0; b--)
            {
                seen += bins[b];
                if (seen >= threshold) return 1000f / ((b + 0.5f) * BinMs);
            }
            return 0f;
        }
    }
}

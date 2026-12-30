using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace RaidOverlay.ModCost
{
    /// <summary>
    /// The clocks behind the numbers. Every timed method calls Enter first and Exit last. Time spent in a timed method
    /// that was called by another one counts only for the inner one, so the mods can be added up without counting twice.
    /// </summary>
    internal static class Timers
    {
        internal const int MaxMethods = 4096, MaxMods = 128;
        private const int MaxDepth = 256;

        private sealed class Track
        {
            public readonly long[] Start = new long[MaxDepth], Inner = new long[MaxDepth];
            public readonly int[] Method = new int[MaxDepth];
            public int Depth;
            public readonly long[] ModTicks = new long[MaxMods];
            public long[] MethodTicks, MethodCalls; // main thread only
            public long Calls;
        }

        [ThreadStatic] private static Track _track;
        private static Track _main;
        private static readonly List<Track> _workers = new List<Track>();
        private static readonly int[] _modOf = new int[MaxMethods];
        private static long[] _workerSeen = new long[MaxMods];

        /// <summary>While off, a timed method costs one check.</summary>
        internal static bool On;

        /// <summary>Call from the main thread.</summary>
        internal static void Begin()
        {
            _main ??= new Track { MethodTicks = new long[MaxMethods], MethodCalls = new long[MaxMethods] };
            _track = _main;
        }

        internal static void Assign(int method, int mod) => _modOf[method] = mod;

        public static int Enter(int method)
        {
            if (!On) return -1;
            Track t = _track ?? NewWorker();
            int d = t.Depth;
            if (d >= MaxDepth) d = 0; // exceptions can leave entries behind on a worker thread
            t.Method[d] = method;
            t.Inner[d] = 0;
            t.Depth = d + 1;
            t.Start[d] = Stopwatch.GetTimestamp();
            return d;
        }

        public static void Exit(int d)
        {
            if (d < 0) return;
            long now = Stopwatch.GetTimestamp();
            Track t = _track;
            if (t == null || t.Depth <= d) return; // started before a frame that ended without it
            t.Depth = d;
            long all = now - t.Start[d], own = all - t.Inner[d];
            int method = t.Method[d];
            t.ModTicks[_modOf[method]] += own;
            t.Calls++;
            if (d > 0) t.Inner[d - 1] += all;
            if (t.MethodTicks == null) return;
            t.MethodTicks[method] += own;
            t.MethodCalls[method]++;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Track NewWorker()
        {
            var t = new Track();
            lock (_workers) _workers.Add(t);
            return _track = t;
        }

        /// <summary>Hands over what the main thread spent per mod since the last call, and starts the next frame.</summary>
        internal static void TakeFrame(long[] ticks, int mods, out long calls)
        {
            Track t = _main;
            t.Depth = 0; // anything still open ended with an exception
            for (int i = 0; i < mods; i++)
            {
                ticks[i] = t.ModTicks[i];
                t.ModTicks[i] = 0;
            }
            calls = t.Calls;
            t.Calls = 0;
        }

        /// <summary>The same for all other threads together.</summary>
        internal static void TakeWorkers(long[] ticks, int mods)
        {
            lock (_workers)
                for (int i = 0; i < mods; i++)
                {
                    long sum = 0;
                    foreach (Track t in _workers) sum += System.Threading.Volatile.Read(ref t.ModTicks[i]);
                    ticks[i] = sum - _workerSeen[i];
                    _workerSeen[i] = sum;
                }
        }

        internal static void ClearMethods()
        {
            Array.Clear(_main.MethodTicks, 0, _main.MethodTicks.Length);
            Array.Clear(_main.MethodCalls, 0, _main.MethodCalls.Length);
        }

        internal static long MethodTicks(int method) => _main.MethodTicks[method];
        internal static long MethodCalls(int method) => _main.MethodCalls[method];
    }
}

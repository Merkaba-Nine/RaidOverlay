using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using HarmonyLib;

namespace RaidOverlay.ModCost
{
    /// <summary>
    /// Sets the timers up while the game starts, and publishes the results once a second while Raid Overlay wants them.
    /// They have to be in place early: once .NET has copied a small, busy method into its callers, a timer on it is never
    /// reached. While nobody is looking, a timer only checks one switch.
    /// Knows nothing about Unity, so it can be tested outside the game.
    ///
    /// The two mods meet in two AppDomain slots and don't need each other to load:
    ///   raidoverlay.modcost.wanted  bool, set by the overlay while it shows the panel
    ///   raidoverlay.modcost.v1      a new Dictionary&lt;string, object&gt; for every update:
    ///     sequence int, state "preparing" | "recording" | "idle" | "error", message string, seconds float, frames int,
    ///     names string[], avgMs float[], worstMs float[], workerMs float[] (all per frame), overheadMs float
    /// </summary>
    internal sealed class Recorder
    {
        public const string WantedKey = "raidoverlay.modcost.wanted", DataKey = "raidoverlay.modcost.v1";
        private const double PrepareMsPerFrame = 3.0, ReportAfterMs = 15000; // no report for a quick look

        private readonly Action<string> _info, _warn;
        private readonly Func<List<(string guid, string name, Assembly main, string folder)>> _listMods;
        private readonly Finder _finder;

        private readonly List<Mod> _mods = new List<Mod>();
        private readonly List<MethodBase> _methods = new List<MethodBase>();
        private readonly List<int> _methodMod = new List<int>();
        private readonly Queue<KeyValuePair<MethodBase, int>> _todo = new Queue<KeyValuePair<MethodBase, int>>();
        private Task<List<KeyValuePair<MethodBase, int>>> _search;
        private int _failed, _patchedMethods, _reported, _refreshed;
        private long _lastLook, _started;
        private bool _wanted, _broken, _searched;
        private int _sequence;
        private double _callCostMs;

        private readonly long[] _frame = new long[Timers.MaxMods], _sum = new long[Timers.MaxMods], _worst = new long[Timers.MaxMods], _worker = new long[Timers.MaxMods];
        private readonly long[] _totalSum = new long[Timers.MaxMods], _totalWorst = new long[Timers.MaxMods], _totalWorker = new long[Timers.MaxMods];
        private long _secondStart, _calls, _totalCalls, _ownTicks;
        private int _frames, _totalFrames;
        private bool _skipFrame;

        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

        public Recorder(Type gameObject, Func<List<(string, string, Assembly, string)>> listMods, Action<string> info, Action<string> warn)
        {
            _finder = new Finder(gameObject);
            _listMods = listMods;
            _info = info;
            _warn = warn;
            Publish("idle", "");
        }

        /// <summary>Once per frame, from the main thread.</summary>
        public void Tick()
        {
            if (_broken) return;
            try
            {
                bool wanted = AppDomain.CurrentDomain.GetData(WantedKey) is true;
                if (wanted != _wanted)
                {
                    _wanted = wanted;
                    if (wanted) Open();
                    else Close();
                }
                if (!Searched()) return;
                if (_todo.Count > 0) Prepare();
                else if (!_wanted) LookForPatches();
                else if (Timers.On) Measure();
                else StartMeasuring();
            }
            catch (Exception ex)
            {
                _broken = true;
                Timers.On = false;
                _warn("Stopped: " + ex);
                Publish("error", "Recorder stopped, see the log");
            }
        }

        private void Open()
        {
            if (!_searched || _todo.Count > 0) Publish("preparing", "Preparing");
            else AddNewPatches();
        }

        private void Begin()
        {
            Timers.Begin();
            _callCostMs = Calibrate();
            var mods = _listMods();
            // Reading through every class takes a while and touches nothing of the game, so it can run on the side.
            _search = Task.Run(() => Search(mods));
        }

        /// <summary>Mods can patch the game later too. Checked every few seconds, and only while not measuring.</summary>
        private void LookForPatches()
        {
            long now = Stopwatch.GetTimestamp();
            if ((now - _lastLook) * TicksToMs < 3000) return;
            _lastLook = now;
            int count = Harmony.GetAllPatchedMethods().Count();
            if (count == _patchedMethods) return;
            _patchedMethods = count;
            AddNewPatches();
        }

        /// <summary>True once the methods to time are known.</summary>
        private bool Searched()
        {
            if (_searched) return true;
            if (_search == null) Begin();
            if (!_search.IsCompleted) return false;
            foreach (var entry in _search.Result) _todo.Enqueue(entry); // throws if the search failed
            _searched = true;
            AddNewPatches();
            return true;
        }

        private void AddNewPatches()
        {
            if (!_searched) return;
            foreach (var entry in _finder.Patches(TimerPatches.HarmonyId)) _todo.Enqueue(entry);
        }

        private List<KeyValuePair<MethodBase, int>> Search(List<(string guid, string name, Assembly main, string folder)> mods)
        {
            var found = new List<KeyValuePair<MethodBase, int>>();
            var mains = new HashSet<Assembly>(mods.Select(m => m.main));
            // One file can hold several plugins, such as SAIN with its own copy of BigBrain. It can only be told apart as a
            // whole, so it goes by the plugin that is named like the file.
            foreach (var (guid, name, main, folder) in mods.OrderByDescending(m => string.Equals(m.name, m.main.GetName().Name, StringComparison.OrdinalIgnoreCase)))
            {
                if (_mods.Count >= Timers.MaxMods - 1) break;
                if (_finder.Knows(main)) continue; // already counted under the name above
                int id = _mods.Count;
                _mods.Add(new Mod { Guid = guid, Name = name });
                var own = new List<Assembly> { main };
                // Bigger mods come in several files. They count as one if they have a folder to themselves.
                if (folder != null && mods.Where(m => m.folder == folder).Select(m => m.main).Distinct().Count() == 1)
                    own.AddRange(AppDomain.CurrentDomain.GetAssemblies().Where(a => !mains.Contains(a) && IsIn(a, folder)));
                foreach (Assembly a in own)
                {
                    if (_finder.Knows(a)) continue;
                    _finder.AddMod(a, id);
                    found.AddRange(_finder.InAssembly(a));
                }
            }
            return found;
        }

        private static bool IsIn(Assembly a, string folder)
        {
            if (a.IsDynamic || string.IsNullOrEmpty(a.Location)) return false;
            string name = a.GetName().Name;
            if (name.StartsWith("System", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal)) return false;
            return string.Equals(Path.GetDirectoryName(a.Location), folder, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A few methods per frame, so the game doesn't freeze.</summary>
        private void Prepare()
        {
            long start = Stopwatch.GetTimestamp();
            do
            {
                var next = _todo.Dequeue();
                MethodBase method = next.Key;
                int mod = next.Value;
                if (mod == Finder.Refresh)
                {
                    try { RefreshPatch.Run(method); _refreshed++; }
                    catch (Exception ex) { Failed(method, ex); }
                    continue;
                }
                int id = _methods.Count + 1; // 0 is the calibration's
                if (id >= Timers.MaxMethods)
                {
                    _warn("Too many methods, " + (_todo.Count + 1) + " are left out.");
                    _todo.Clear();
                    break;
                }
                _methods.Add(method);
                _methodMod.Add(mod);
                Timers.Assign(id, mod);
                try
                {
                    TimerPatches.Time(method, id);
                    _mods[mod].Methods++;
                }
                catch (Exception ex)
                {
                    Failed(method, ex);
                }
            }
            while (_todo.Count > 0 && (Stopwatch.GetTimestamp() - start) * TicksToMs < PrepareMsPerFrame);

            if (_todo.Count > 0)
            {
                if (_wanted && _methods.Count % 8 == 0) Publish("preparing", "Preparing " + _methods.Count + " of " + (_methods.Count + _todo.Count));
                return;
            }
            if (_methods.Count - _reported < 10 && _reported > 0) return; // a few late patches
            _reported = _methods.Count;
            _info("Timing " + _mods.Sum(m => m.Methods) + " methods" + (_failed > 0 ? ", " + _failed + " can't be timed" : "") + ": " +
                  string.Join(", ", _mods.Where(m => m.Methods > 0).Select(m => m.Name + " " + m.Methods)) +
                  ". Refreshed " + _refreshed + " patches. Each timing costs about " + (_callCostMs * 1e6).ToString("F0") + " ns.");
        }

        private void Failed(MethodBase method, Exception ex)
        {
            if (++_failed <= 5) _warn("Can't time " + method.DeclaringType?.FullName + "." + method.Name + ": " + ex.GetType().Name + " " + ex.Message);
        }

        private void StartMeasuring()
        {
            int n = _mods.Count;
            Array.Clear(_sum, 0, _sum.Length);
            Array.Clear(_worst, 0, _worst.Length);
            Array.Clear(_totalSum, 0, _totalSum.Length);
            Array.Clear(_totalWorst, 0, _totalWorst.Length);
            Array.Clear(_totalWorker, 0, _totalWorker.Length);
            _calls = _totalCalls = _ownTicks = 0;
            _frames = _totalFrames = 0;
            Timers.ClearMethods();
            Timers.TakeWorkers(_worker, n);
            Timers.TakeFrame(_frame, n, out _);
            _secondStart = _started = Stopwatch.GetTimestamp();
            _skipFrame = true; // the first one is only part of a frame
            Timers.On = true;
            Publish("preparing", "Starting");
        }

        private void Measure()
        {
            long now = Stopwatch.GetTimestamp();
            int n = _mods.Count;
            Timers.TakeFrame(_frame, n, out long calls);
            if (_skipFrame)
            {
                _skipFrame = false;
                Timers.ClearMethods();
                _secondStart = now;
                return;
            }
            _frames++;
            _calls += calls;
            for (int i = 0; i < n; i++)
            {
                long t = _frame[i];
                _sum[i] += t;
                if (t > _worst[i]) _worst[i] = t;
            }

            double seconds = (now - _secondStart) / (double)Stopwatch.Frequency;
            if (seconds >= 1.0)
            {
                Timers.TakeWorkers(_worker, n);
                AddToTotals(n);
                Publish("recording", "", (float)seconds);
                Array.Clear(_sum, 0, n);
                Array.Clear(_worst, 0, n);
                _calls = _ownTicks = 0;
                _frames = 0;
                _secondStart = now;
            }
            _ownTicks += Stopwatch.GetTimestamp() - now;
        }

        private void AddToTotals(int n)
        {
            for (int i = 0; i < n; i++)
            {
                _totalSum[i] += _sum[i];
                _totalWorker[i] += _worker[i];
                if (_worst[i] > _totalWorst[i]) _totalWorst[i] = _worst[i];
            }
            _totalFrames += _frames;
            _totalCalls += _calls;
        }

        private void Close()
        {
            bool was = Timers.On;
            Timers.On = false;
            Publish("idle", "");
            if (was)
            {
                Timers.TakeWorkers(_worker, _mods.Count);
                AddToTotals(_mods.Count); // the last part of a second
            }
            if (was && (Stopwatch.GetTimestamp() - _started) * TicksToMs > ReportAfterMs) WriteReport();
        }

        private void Publish(string state, string message, float seconds = 0f)
        {
            var d = new Dictionary<string, object> { ["sequence"] = ++_sequence, ["state"] = state, ["message"] = message };
            if (state == "recording")
            {
                int[] shown = Enumerable.Range(0, _mods.Count).Where(i => _mods[i].Methods > 0).ToArray();
                double perFrame = TicksToMs / _frames;
                d["seconds"] = seconds;
                d["frames"] = _frames;
                d["names"] = shown.Select(i => _mods[i].Name).ToArray();
                d["avgMs"] = shown.Select(i => (float)(_sum[i] * perFrame)).ToArray();
                d["worstMs"] = shown.Select(i => (float)(_worst[i] * TicksToMs)).ToArray();
                d["workerMs"] = shown.Select(i => (float)(_worker[i] * perFrame)).ToArray();
                d["overheadMs"] = (float)(_calls * _callCostMs / _frames + _ownTicks * perFrame);
            }
            AppDomain.CurrentDomain.SetData(DataKey, d);
        }

        /// <summary>What was measured since the panel opened, for BepInEx's log.</summary>
        private void WriteReport()
        {
            double perFrame = TicksToMs / _totalFrames;
            var sb = new StringBuilder(2000);
            sb.Append("Mod cost over ").Append(_totalFrames).Append(" frames, ms per frame. Timing itself: ")
              .Append((_totalCalls * _callCostMs / _totalFrames).ToString("F3")).Append(" ms, ")
              .Append((_totalCalls / _totalFrames).ToString()).Append(" calls.");
            var byMod = Enumerable.Range(0, _methods.Count).ToLookup(i => _methodMod[i]);
            foreach (int m in Enumerable.Range(0, _mods.Count).Where(i => _totalSum[i] > 0 || _totalWorker[i] > 0).OrderByDescending(i => _totalSum[i]))
            {
                sb.Append("\n  ").Append(_mods[m].Name).Append(": average ").Append((_totalSum[m] * perFrame).ToString("F3"))
                  .Append(", worst ").Append((_totalWorst[m] * TicksToMs).ToString("F1"));
                if (_totalWorker[m] > 0) sb.Append(", other threads ").Append((_totalWorker[m] * perFrame).ToString("F3"));
                foreach (int i in byMod[m].OrderByDescending(i => Timers.MethodTicks(i + 1)).Take(5))
                {
                    long ticks = Timers.MethodTicks(i + 1);
                    if (ticks * perFrame < 0.001) break;
                    sb.Append("\n      ").Append((ticks * perFrame).ToString("F3")).Append("  ").Append(_methods[i].DeclaringType?.FullName).Append('.').Append(_methods[i].Name)
                      .Append("  (").Append((Timers.MethodCalls(i + 1) / (double)_totalFrames).ToString("F1")).Append(" calls)");
                }
            }
            _info(sb.ToString());
        }

        #region What one timing costs

        private double Calibrate()
        {
            Timers.Assign(0, Timers.MaxMods - 1); // a slot no mod uses
            MethodInfo sample = typeof(Recorder).GetMethod(nameof(Sample), BindingFlags.NonPublic | BindingFlags.Static);
            TimerPatches.Time(sample, 0);
            Timers.On = true;
            double best = double.MaxValue;
            for (int round = 0; round < 6; round++)
            {
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < 5000; i++) Sample(i);
                best = Math.Min(best, (Stopwatch.GetTimestamp() - start) * TicksToMs / 5000);
            }
            Timers.On = false;
            return best;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Sample(int i) => i + 1;

        #endregion
    }
}

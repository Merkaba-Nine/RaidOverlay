using System;
using System.Collections.Generic;
using System.Linq;

namespace RaidOverlay
{
    /// <summary>
    /// The numbers from the separate Mod Cost mod. The two meet in AppDomain slots, so neither needs the other to load.
    /// The recorder puts a new dictionary there about once a second, described in its Recorder.cs.
    /// </summary>
    internal sealed class ModCostFeed
    {
        private const string WantedKey = "raidoverlay.modcost.wanted", DataKey = "raidoverlay.modcost.v1";
        private const int AverageSeconds = 5, WorstSeconds = 60;
        /// <summary>These mods get a row of their own however little they cost.</summary>
        private static bool IsPinned(string name) => name == "Director" || name == "SAIN Skin";

        public sealed class Mod
        {
            public string Name;
            public float Average, Worst, Usual; // ms per frame. Usual is over the whole minute, and keeps the order steady.
            internal readonly float[] Spent = new float[WorstSeconds], Peak = new float[WorstSeconds];
        }

        private readonly Dictionary<string, Mod> _mods = new Dictionary<string, Mod>();
        private readonly float[] _frames = new float[WorstSeconds], _seconds = new float[WorstSeconds], _overhead = new float[WorstSeconds];
        private int _slot, _filled, _sequence;
        private float _lastNews, _stoppedAt;
        private bool _wanted;

        /// <summary>Mods that cost anything, the dearest first.</summary>
        public readonly List<Mod> Mods = new List<Mod>();
        public float TotalMs, FrameMs, OverheadMs;
        /// <summary>Why there are no numbers, or empty.</summary>
        public string Message = "";

        /// <summary>Tells the recorder whether to measure. Returns true if the panel needs a refresh.</summary>
        public bool Want(bool on, float now)
        {
            if (on == _wanted) return false;
            _wanted = on;
            AppDomain.CurrentDomain.SetData(WantedKey, on);
            if (!on)
            {
                _stoppedAt = now;
                return false;
            }
            _lastNews = now;
            // A short break, such as a look at the inventory, keeps the numbers.
            if (_filled > 0 && now - _stoppedAt < WorstSeconds) return false;
            _mods.Clear();
            Mods.Clear();
            Array.Clear(_frames, 0, _frames.Length);
            Array.Clear(_seconds, 0, _seconds.Length);
            Array.Clear(_overhead, 0, _overhead.Length);
            _slot = _filled = 0;
            Message = "Starting";
            return true;
        }

        /// <summary>Returns true when there is something new to show.</summary>
        public bool Poll(float now)
        {
            if (!_wanted) return false;
            if (!(AppDomain.CurrentDomain.GetData(DataKey) is Dictionary<string, object> d))
                return Say("The Mod Cost recorder isn't installed");
            int sequence = Get<int>(d, "sequence");
            if (sequence == _sequence) return now - _lastNews > 5f && Say("No numbers from the recorder");
            _sequence = sequence;
            string state = Get<string>(d, "state");
            if (state == "idle") return false; // it hasn't noticed the request yet
            _lastNews = now;
            if (state != "recording") return Say(Get<string>(d, "message") ?? "Starting");

            var names = Get<string[]>(d, "names");
            var average = Get<float[]>(d, "avgMs");
            var worst = Get<float[]>(d, "worstMs");
            int frames = Get<int>(d, "frames");
            if (names == null || average == null || worst == null || average.Length != names.Length || worst.Length != names.Length || frames <= 0)
                return Say("The recorder is a different version");
            Add(names, average, worst, frames, Get<float>(d, "seconds"), Get<float>(d, "overheadMs"));
            Message = "";
            return true;
        }

        private void Add(string[] names, float[] average, float[] worst, int frames, float seconds, float overhead)
        {
            foreach (Mod m in _mods.Values) m.Spent[_slot] = m.Peak[_slot] = 0f;
            for (int i = 0; i < names.Length; i++)
            {
                if (!_mods.TryGetValue(names[i], out Mod m)) _mods[names[i]] = m = new Mod { Name = names[i] };
                m.Spent[_slot] += Math.Max(0f, average[i]) * frames; // -1 is not measured
                m.Peak[_slot] = Math.Max(m.Peak[_slot], worst[i]);
            }
            _frames[_slot] = frames;
            _seconds[_slot] = seconds;
            _overhead[_slot] = overhead * frames;
            _slot = (_slot + 1) % WorstSeconds;
            if (_filled < WorstSeconds) _filled++;

            float recent = Recent(_frames), all = _frames.Sum();
            FrameMs = Recent(_seconds) * 1000f / recent;
            OverheadMs = Recent(_overhead) / recent;
            TotalMs = 0f;
            Mods.Clear();
            foreach (Mod m in _mods.Values)
            {
                m.Average = Recent(m.Spent) / recent;
                m.Worst = m.Peak.Max();
                m.Usual = m.Spent.Sum() / all;
                TotalMs += m.Average;
                if (m.Average >= 0.005f || m.Worst >= 0.05f || IsPinned(m.Name)) Mods.Add(m);
            }
            Mods.Sort((a, b) => b.Usual.CompareTo(a.Usual));
        }

        /// <summary>Moves pinned mods up if they would end up among the "Others", when only so many mods can be named.</summary>
        public void KeepPinnedNamed(int named)
        {
            for (int i = named; i < Mods.Count; i++)
            {
                if (!IsPinned(Mods[i].Name)) continue;
                int room = named - 1; // the lowest named row that no pinned mod holds
                while (room >= 0 && IsPinned(Mods[room].Name)) room--;
                if (room < 0) return;
                Mod pinned = Mods[i];
                Mods.RemoveAt(i);
                Mods.Insert(named, Mods[room]); // the one it replaces joins the "Others"
                Mods.RemoveAt(room);
                Mods.Insert(named - 1, pinned);
            }
        }

        /// <summary>The sum over the last few seconds.</summary>
        private float Recent(float[] values)
        {
            float sum = 0f;
            for (int i = 1; i <= Math.Min(AverageSeconds, _filled); i++) sum += values[(_slot - i + WorstSeconds) % WorstSeconds];
            return sum;
        }

        private bool Say(string message)
        {
            if (Message == message) return false;
            Message = message;
            return true;
        }

        private static T Get<T>(Dictionary<string, object> d, string key) => d.TryGetValue(key, out object v) && v is T t ? t : default;
    }
}

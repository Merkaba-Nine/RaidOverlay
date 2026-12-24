namespace RaidOverlay
{
    internal enum Limit { None, Gpu, Cpu }

    /// <summary>
    /// Works out what is holding the frame rate back. GPU limited: the graphics card is flat out.
    /// CPU limited: the card has time to spare while the game's main thread is flat out.
    /// Anything else (frame rate cap, V-Sync, or unclear) shows no tag rather than guessing.
    /// Separate on and off levels stop the tag flickering.
    /// </summary>
    internal sealed class LimitDetector
    {
        private float _gpu = -1f, _main = -1f;
        public Limit Current { get; private set; }

        public void Reset()
        {
            _gpu = _main = -1f;
            Current = Limit.None;
        }

        public void Add(float gpuPercent, float mainThreadPercent)
        {
            if (gpuPercent < 0f) { Reset(); return; }
            _gpu = _gpu < 0f ? gpuPercent : (_gpu + gpuPercent) * 0.5f;
            if (mainThreadPercent >= 0f) _main = _main < 0f ? mainThreadPercent : (_main + mainThreadPercent) * 0.5f;

            if (_gpu >= (Current == Limit.Gpu ? 90f : 95f)) Current = Limit.Gpu;
            else if (_gpu < 90f && _main >= (Current == Limit.Cpu ? 80f : 88f)) Current = Limit.Cpu;
            else Current = Limit.None;
        }
    }
}

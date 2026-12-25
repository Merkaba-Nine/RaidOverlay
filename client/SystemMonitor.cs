using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace RaidOverlay
{
    /// <summary>
    /// Reads CPU, GPU, RAM and VRAM once a second on a background thread, so the game thread never waits on Windows.
    /// Everything comes from Windows itself, so it works the same on NVIDIA, AMD and Intel.
    /// The thread does nothing while <see cref="Active"/> is false, and creates no garbage while sampling.
    /// </summary>
    internal sealed unsafe class SystemMonitor : IDisposable
    {
        /// <summary>Set by the plugin: sample only while something needs the numbers.</summary>
        public volatile bool Active;
        /// <summary>Also read the extras for the large view: each core, GPU temperature, Tarkov's RAM.</summary>
        public volatile bool Detailed;
        /// <summary>Seconds between samples.</summary>
        public volatile int Interval = 1;
        /// <summary>Also read the game drive's temperature and speeds for the large view.</summary>
        public volatile bool WantDrive;

        // Percentages 0-100, or -1 when not known (yet).
        public volatile float CpuPercent = -1f;
        public volatile float GpuPercent = -1f;
        public volatile float RamPercent = -1f;
        /// <summary>How busy the game's main thread is, as a share of one CPU core.</summary>
        public volatile float MainThreadPercent = -1f;

        /// <summary>Usage of each logical core. CoreCount stays 0 until the first reading.</summary>
        public readonly float[] Cores = new float[64];
        public volatile int CoreCount;
        /// <summary>GPU temperature in Celsius, or -1 when the driver doesn't report it.</summary>
        public volatile float GpuTemperature = -1f;
        /// <summary>Temperature of the drive the game is on in Celsius, or -1 when it doesn't report it.</summary>
        public volatile float DriveCelsius = -1f;
        /// <summary>For example "SSD C:".</summary>
        public string DriveLabel => _drive.Label;
        public string DriveStatus => _drive.Status;
        /// <summary>MB per second by all programs, or -1 when not known (yet).</summary>
        public volatile float DriveRead = -1f, DriveWrite = -1f;
        /// <summary>True when the drive reports at least one of temperature and speed.</summary>
        public volatile bool HasDrive;
        public volatile float RamTotalMb;
        public volatile float RamUsedMb;
        public volatile float ProcessRamMb;

        public volatile float SystemUsedMb;
        public volatile float ProcessUsedMb;
        public volatile bool HasSystem;
        public volatile bool HasProcess;
        public volatile float TotalMb;

        /// <summary>Goes up by one after every full sample.</summary>
        public volatile int SampleId;
        /// <summary>True once start-up is done and AdapterName / LastError can be read.</summary>
        public volatile bool Ready;
        public string AdapterName { get; private set; } = "Unknown GPU";
        public string LastError { get; private set; }

        private IntPtr _adapter3 = IntPtr.Zero;
        private QueryVideoMemoryInfoDelegate _queryVideoMemoryInfo;
        private bool _haveLuid;
        private ulong _luid;

        private IntPtr _query = IntPtr.Zero;
        private IntPtr _memCounter = IntPtr.Zero;
        private IntPtr _engineCounter = IntPtr.Zero;
        private IntPtr _buffer = IntPtr.Zero;
        private uint _bufferSize;
        private readonly double[] _engines = new double[PdhInstance.EngineSlots];

        private ulong _lastIdle, _lastBusyAndIdle;
        private IntPtr _mainThread = IntPtr.Zero;
        private long _lastMainTicks, _lastMainStamp;

        private readonly long[] _coreIdle = new long[64];
        private readonly long[] _coreAll = new long[64];
        private bool _coresPrimed;
        private uint _kmtAdapter;
        private bool _kmtTried;

        private const double DriveSeconds = 10.0; // drives warm up slowly, so there is no need to ask often
        private readonly GameDrive _drive = new GameDrive();
        private readonly string _gameFolder;
        private long _driveStamp;

        private Thread _thread;
        private volatile bool _running;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);

        #region Native

        [StructLayout(LayoutKind.Sequential)]
        private struct DXGI_QUERY_VIDEO_MEMORY_INFO
        {
            public ulong Budget;
            public ulong CurrentUsage;
            public ulong AvailableForReservation;
            public ulong CurrentReservation;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DXGI_ADAPTER_DESC1
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string Description;
            public uint VendorId;
            public uint DeviceId;
            public uint SubSysId;
            public uint Revision;
            public UIntPtr DedicatedVideoMemory;
            public UIntPtr DedicatedSystemMemory;
            public UIntPtr SharedSystemMemory;
            public uint LuidLowPart;
            public int LuidHighPart;
            public uint Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint Length;
            public uint MemoryLoad;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
        }

        private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int EnumAdapters1Delegate(IntPtr self, uint index, out IntPtr adapter);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetDesc1Delegate(IntPtr self, out DXGI_ADAPTER_DESC1 desc);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryVideoMemoryInfoDelegate(IntPtr self, uint nodeIndex, int segmentGroup, out DXGI_QUERY_VIDEO_MEMORY_INFO info);

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQueryW(string dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounterW(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);

        [DllImport("kernel32.dll")]
        private static extern int GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

        [DllImport("kernel32.dll")]
        private static extern int GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern int DuplicateHandle(IntPtr sourceProcess, IntPtr source, IntPtr targetProcess, out IntPtr target, uint access, int inherit, uint options);

        [DllImport("kernel32.dll")]
        private static extern int GetThreadTimes(IntPtr thread, out long created, out long exited, out long kernel, out long user);

        [DllImport("kernel32.dll")]
        private static extern int CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct CoreTimes
        {
            public long Idle, Kernel, User, Dpc, Interrupt;
            public uint InterruptCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_MEMORY_COUNTERS
        {
            public uint Size, PageFaultCount;
            public UIntPtr PeakWorkingSet, WorkingSet, QuotaPeakPaged, QuotaPaged, QuotaPeakNonPaged, QuotaNonPaged, Pagefile, PeakPagefile;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_OPENADAPTERFROMLUID
        {
            public uint LuidLow;
            public int LuidHigh;
            public uint Adapter;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_QUERYADAPTERINFO
        {
            public uint Adapter;
            public int Type;
            public IntPtr Data;
            public uint DataSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_ADAPTER_PERFDATA
        {
            public uint PhysicalAdapterIndex;
            public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOC, MemoryBandwidth, PCIEBandwidth;
            public uint FanRPM;
            public uint Power;
            public uint Temperature; // tenths of a degree Celsius
            public byte PowerStateOverride;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int infoClass, CoreTimes* buffer, uint size, out uint written);

        [DllImport("kernel32.dll")]
        private static extern int K32GetProcessMemoryInfo(IntPtr process, out PROCESS_MEMORY_COUNTERS counters, uint size);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTOpenAdapterFromLuid(ref D3DKMT_OPENADAPTERFROMLUID open);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO query);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTCloseAdapter(ref uint adapter);

        private const int SystemProcessorPerformanceInformation = 8;
        private const int KMTQAITYPE_ADAPTERPERFDATA = 62;
        private const uint DUPLICATE_SAME_ACCESS = 2;
        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const uint PDH_FMT_LARGE = 0x00000400;
        private const uint PDH_FMT_NOCAP100 = 0x00008000;
        private const uint PDH_MORE_DATA = 0x800007D2;

        // PDH_FMT_COUNTERVALUE_ITEM_W on 64-bit (Tarkov is 64-bit only).
        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PdhItem
        {
            [FieldOffset(0)] public char* Name;
            [FieldOffset(8)] public uint Status;
            [FieldOffset(16)] public long Large;
            [FieldOffset(16)] public double Double;
        }

        #endregion

        public SystemMonitor(string gameFolder) => _gameFolder = gameFolder;

        /// <summary>Call from the game's main thread: that is the thread the CPU limited check watches.</summary>
        public void Start()
        {
            try
            {
                IntPtr process = GetCurrentProcess();
                if (DuplicateHandle(process, GetCurrentThread(), process, out _mainThread, 0, 0, DUPLICATE_SAME_ACCESS) == 0)
                    _mainThread = IntPtr.Zero;
            }
            catch { _mainThread = IntPtr.Zero; }

            _running = true;
            _thread = new Thread(Loop) { IsBackground = true, Name = "RaidOverlay monitor", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        /// <summary>Sample soon instead of waiting for the next second.</summary>
        public void Poke() => _wake.Set();

        private void Loop()
        {
            InitDxgi();
            InitPdh();
            // One reading up front, so the large view knows whether to make room for it.
            if (WantDrive) SampleDrive();
            Ready = true;

            bool primed = false;
            while (_running)
            {
                if (!Active)
                {
                    primed = false;
                    _wake.WaitOne(); // asleep until Poke
                    continue;
                }

                try
                {
                    // Usage is measured between two readings, so after a pause take a starting point first.
                    Sample(publish: primed);
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                }

                if (primed)
                {
                    _wake.WaitOne(Interval * 1000);
                }
                else
                {
                    primed = true;
                    Thread.Sleep(300);
                }
            }
        }

        private void Sample(bool publish)
        {
            SampleCpu(publish);
            SampleMainThread(publish);
            SampleRam();
            SampleDxgi();
            SamplePdh(publish);
            if (Detailed) SampleDetails();
            else
            {
                _coresPrimed = false;
                if (HasDrive)
                {
                    _drive.ResetSpeed();
                    DriveRead = DriveWrite = -1f;
                }
            }
            if (publish) SampleId++;
        }

        private void SampleCpu(bool publish)
        {
            if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user) == 0) return;
            ulong all = kernel + user; // Windows counts idle time as kernel time
            ulong dAll = all - _lastBusyAndIdle, dIdle = idle - _lastIdle;
            // Ignore very short gaps: these counters only move every 15 ms or so.
            if (publish && dAll < 500000UL) return;
            _lastBusyAndIdle = all;
            _lastIdle = idle;
            if (publish) CpuPercent = dIdle >= dAll ? 0f : (float)((dAll - dIdle) * 100.0 / dAll);
        }

        private void SampleMainThread(bool publish)
        {
            if (_mainThread == IntPtr.Zero) return;
            if (GetThreadTimes(_mainThread, out _, out _, out long kernel, out long user) == 0) return;
            long used = kernel + user;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double elapsed = (now - _lastMainStamp) * 1e7 / System.Diagnostics.Stopwatch.Frequency;
            if (publish && elapsed < 2000000.0) return;
            if (publish) MainThreadPercent = (float)Math.Min(100.0, (used - _lastMainTicks) * 100.0 / elapsed);
            _lastMainTicks = used;
            _lastMainStamp = now;
        }

        private void SampleRam()
        {
            var status = new MEMORYSTATUSEX { Length = (uint)sizeof(MEMORYSTATUSEX) };
            if (GlobalMemoryStatusEx(ref status) == 0) return;
            RamPercent = status.MemoryLoad;
            RamTotalMb = status.TotalPhys / (1024f * 1024f);
            RamUsedMb = (status.TotalPhys - status.AvailPhys) / (1024f * 1024f);
        }

        private bool _coresFailed, _processRamFailed;

        private void SampleDetails()
        {
            // Each reading stands alone: one missing Windows call must not take the others with it.
            if (!_coresFailed)
            {
                try { SampleCores(); }
                catch (Exception ex) { _coresFailed = true; LastError = "Cores: " + ex.Message; }
            }
            if (!_processRamFailed)
            {
                try
                {
                    uint size = (uint)sizeof(PROCESS_MEMORY_COUNTERS);
                    if (K32GetProcessMemoryInfo(GetCurrentProcess(), out PROCESS_MEMORY_COUNTERS c, size) != 0)
                        ProcessRamMb = c.WorkingSet.ToUInt64() / (1024f * 1024f);
                }
                catch (Exception ex) { _processRamFailed = true; LastError = "Process RAM: " + ex.Message; }
            }
            try { SampleTemperature(); }
            catch { _kmtTried = true; _kmtAdapter = 0; GpuTemperature = -1f; }
            if (WantDrive) SampleDrive();
        }

        private void SampleDrive()
        {
            _drive.Open(_gameFolder); // only does something the first time
            _drive.MeasureSpeed();
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (now - _driveStamp >= DriveSeconds * System.Diagnostics.Stopwatch.Frequency)
            {
                _driveStamp = now;
                _drive.ReadTemperature();
            }
            DriveCelsius = _drive.Celsius;
            DriveRead = _drive.ReadSpeed;
            DriveWrite = _drive.WriteSpeed;
            HasDrive = _drive.HasSpeed || _drive.Celsius >= 0f;
        }

        private void SampleCores()
        {
            CoreTimes* times = stackalloc CoreTimes[64];
            if (NtQuerySystemInformation(SystemProcessorPerformanceInformation, times, (uint)(64 * sizeof(CoreTimes)), out uint written) != 0) return;
            int n = Math.Min(64, (int)(written / (uint)sizeof(CoreTimes)));
            for (int i = 0; i < n; i++)
            {
                long all = times[i].Kernel + times[i].User; // kernel time includes idle time
                long dAll = all - _coreAll[i], dIdle = times[i].Idle - _coreIdle[i];
                if (_coresPrimed && dAll < 500000) continue;
                if (_coresPrimed) Cores[i] = (float)Math.Max(0.0, Math.Min(100.0, (dAll - dIdle) * 100.0 / dAll));
                _coreAll[i] = all;
                _coreIdle[i] = times[i].Idle;
            }
            if (_coresPrimed) CoreCount = n;
            _coresPrimed = true;
        }

        private void SampleTemperature()
        {
            if (!_kmtTried)
            {
                if (!_haveLuid) return;
                _kmtTried = true;
                var open = new D3DKMT_OPENADAPTERFROMLUID { LuidLow = (uint)_luid, LuidHigh = (int)(_luid >> 32) };
                if (D3DKMTOpenAdapterFromLuid(ref open) == 0) _kmtAdapter = open.Adapter;
            }
            if (_kmtAdapter == 0) return;
            D3DKMT_ADAPTER_PERFDATA data = default;
            var query = new D3DKMT_QUERYADAPTERINFO
            {
                Adapter = _kmtAdapter,
                Type = KMTQAITYPE_ADAPTERPERFDATA,
                Data = (IntPtr)(&data),
                DataSize = (uint)sizeof(D3DKMT_ADAPTER_PERFDATA)
            };
            bool ok = D3DKMTQueryAdapterInfo(ref query) == 0 && data.Temperature > 0 && data.Temperature < 1500;
            GpuTemperature = ok ? data.Temperature / 10f : -1f;
        }

        private void InitDxgi()
        {
            IntPtr factory = IntPtr.Zero;
            try
            {
                Guid iidFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
                if (CreateDXGIFactory1(ref iidFactory1, out factory) != 0 || factory == IntPtr.Zero)
                {
                    LastError = "CreateDXGIFactory1 failed";
                    return;
                }

                var enumAdapters1 = Marshal.GetDelegateForFunctionPointer<EnumAdapters1Delegate>(
                    Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory), 12 * IntPtr.Size));

                // Pick the hardware adapter with the most dedicated VRAM (the gaming GPU, not an iGPU).
                IntPtr best = IntPtr.Zero;
                DXGI_ADAPTER_DESC1 bestDesc = default;
                for (uint i = 0; i < 16; i++)
                {
                    if (enumAdapters1(factory, i, out IntPtr adapter) != 0 || adapter == IntPtr.Zero)
                        break;

                    var getDesc1 = Marshal.GetDelegateForFunctionPointer<GetDesc1Delegate>(
                        Marshal.ReadIntPtr(Marshal.ReadIntPtr(adapter), 10 * IntPtr.Size));

                    if (getDesc1(adapter, out DXGI_ADAPTER_DESC1 desc) == 0 &&
                        (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) == 0 &&
                        (best == IntPtr.Zero || desc.DedicatedVideoMemory.ToUInt64() > bestDesc.DedicatedVideoMemory.ToUInt64()))
                    {
                        if (best != IntPtr.Zero) Marshal.Release(best);
                        best = adapter;
                        bestDesc = desc;
                    }
                    else
                    {
                        Marshal.Release(adapter);
                    }
                }

                if (best == IntPtr.Zero)
                {
                    LastError = "No hardware GPU adapter found";
                    return;
                }

                TotalMb = bestDesc.DedicatedVideoMemory.ToUInt64() / (1024f * 1024f);
                AdapterName = (bestDesc.Description ?? "GPU").Trim();
                _luid = ((ulong)(uint)bestDesc.LuidHighPart << 32) | bestDesc.LuidLowPart;
                _haveLuid = true;

                Guid iidAdapter3 = new Guid("645967A4-1392-4310-A798-8053CE3E93FD");
                Marshal.QueryInterface(best, ref iidAdapter3, out _adapter3);
                Marshal.Release(best);

                if (_adapter3 != IntPtr.Zero)
                {
                    _queryVideoMemoryInfo = Marshal.GetDelegateForFunctionPointer<QueryVideoMemoryInfoDelegate>(
                        Marshal.ReadIntPtr(Marshal.ReadIntPtr(_adapter3), 14 * IntPtr.Size));
                }
            }
            catch (Exception ex)
            {
                LastError = "DXGI: " + ex.Message;
            }
            finally
            {
                if (factory != IntPtr.Zero) Marshal.Release(factory);
            }
        }

        private void InitPdh()
        {
            try
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0)
                {
                    _query = IntPtr.Zero;
                    LastError = "PdhOpenQuery failed";
                    return;
                }
                if (PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _memCounter) != 0)
                {
                    _memCounter = IntPtr.Zero;
                    LastError = "GPU Adapter Memory counter unavailable";
                }
                if (PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _engineCounter) != 0)
                {
                    _engineCounter = IntPtr.Zero;
                    LastError = "GPU Engine counter unavailable";
                }
            }
            catch (Exception ex)
            {
                LastError = "PDH: " + ex.Message;
                _query = _memCounter = _engineCounter = IntPtr.Zero;
            }
        }

        private void SampleDxgi()
        {
            if (_adapter3 == IntPtr.Zero || _queryVideoMemoryInfo == null) return;
            if (_queryVideoMemoryInfo(_adapter3, 0, 0, out DXGI_QUERY_VIDEO_MEMORY_INFO info) == 0)
            {
                ProcessUsedMb = info.CurrentUsage / (1024f * 1024f);
                HasProcess = true;
            }
        }

        private void SamplePdh(bool publish)
        {
            if (_query == IntPtr.Zero || PdhCollectQueryData(_query) != 0) return;

            PdhItem* items = Read(_memCounter, PDH_FMT_LARGE, out uint count);
            if (items != null)
            {
                long matched = 0, largest = 0;
                bool any = false;
                for (uint i = 0; i < count; i++)
                {
                    if (items[i].Status > 1) continue;
                    long value = items[i].Large;
                    if (value > largest) largest = value;
                    if (_haveLuid && PdhInstance.TryParse(items[i].Name, out ulong luid, out _) && luid == _luid)
                    {
                        matched += value;
                        any = true;
                    }
                }
                SystemUsedMb = (any ? matched : largest) / (1024f * 1024f);
                HasSystem = true;
            }

            if (!publish || !_haveLuid) return;
            items = Read(_engineCounter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out count);
            if (items == null) return;

            // One entry per process per GPU engine. Add up the processes, then take the busiest engine, like Task Manager.
            Array.Clear(_engines, 0, _engines.Length);
            bool found = false;
            for (uint i = 0; i < count; i++)
            {
                if (items[i].Status > 1) continue;
                if (!PdhInstance.TryParse(items[i].Name, out ulong luid, out int engine) || luid != _luid || engine < 0) continue;
                _engines[engine] += items[i].Double;
                found = true;
            }
            if (!found) return;
            double busiest = 0;
            for (int i = 0; i < _engines.Length; i++) if (_engines[i] > busiest) busiest = _engines[i];
            GpuPercent = (float)Math.Min(100.0, busiest);
        }

        private PdhItem* Read(IntPtr counter, uint format, out uint count)
        {
            count = 0;
            if (counter == IntPtr.Zero) return null;
            // The list grows when programs start, so allow a second try with a bigger buffer.
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint size = _bufferSize;
                uint status = PdhGetFormattedCounterArrayW(counter, format, ref size, out count, _buffer);
                if (status == 0) return _buffer == IntPtr.Zero ? null : (PdhItem*)_buffer;
                if (status != PDH_MORE_DATA) return null;
                if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                _bufferSize = size + 16384;
                _buffer = Marshal.AllocHGlobal((int)_bufferSize);
            }
            return null;
        }

        public void Dispose()
        {
            _running = false;
            _wake.Set();
            // If the thread is stuck in Windows, leave its handles alone; the process is closing anyway.
            if (_thread != null && !_thread.Join(2000)) return;

            if (_adapter3 != IntPtr.Zero) { Marshal.Release(_adapter3); _adapter3 = IntPtr.Zero; }
            if (_kmtAdapter != 0) { try { D3DKMTCloseAdapter(ref _kmtAdapter); } catch { } _kmtAdapter = 0; }
            _drive.Dispose();
            if (_query != IntPtr.Zero) { PdhCloseQuery(_query); _query = IntPtr.Zero; }
            if (_buffer != IntPtr.Zero) { Marshal.FreeHGlobal(_buffer); _buffer = IntPtr.Zero; }
            if (_mainThread != IntPtr.Zero) { CloseHandle(_mainThread); _mainThread = IntPtr.Zero; }
        }
    }
}

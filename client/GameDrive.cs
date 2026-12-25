using System;
using System.Runtime.InteropServices;
using System.Text;

namespace RaidOverlay
{
    /// <summary>
    /// Asks Windows about the drive the game is on: its temperature, and how much is read and written, by all programs.
    /// Needs no administrator rights: the drive is opened without access to its contents, which is enough for this.
    /// Most NVMe SSDs report a temperature. Many SATA drives and nearly all USB drives don't, and then it stops asking.
    /// Used only on the system monitor's thread, because a busy drive can take a moment to reply.
    /// </summary>
    internal sealed unsafe class GameDrive : IDisposable
    {
        private enum Source { Unknown, Windows, NvmeHealthLog }

        /// <summary>For example "SSD C:".</summary>
        public string Label { get; private set; } = "Drive";
        /// <summary>Celsius, or -1 when the drive doesn't report it.</summary>
        public float Celsius { get; private set; } = -1f;
        /// <summary>MB per second, or -1 until there are two readings to compare.</summary>
        public float ReadSpeed { get; private set; } = -1f;
        public float WriteSpeed { get; private set; } = -1f;
        public bool HasSpeed => !_speedFailed;
        /// <summary>How reading the temperature went, for the log.</summary>
        public string Status { get; private set; } = "not checked";

        private const int MaxFailures = 3;
        private const int BufferSize = 1024;
        private static readonly IntPtr Invalid = new IntPtr(-1);

        private IntPtr _drive = Invalid;
        private Source _source;
        private int _failures;
        private bool _opened, _givenUp;
        private bool _speedFailed = true; // until the drive is open
        private long _lastRead, _lastWritten, _lastStamp;

        #region Native

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern int DeviceIoControl(IntPtr device, uint code, void* input, uint inputSize, void* output, uint outputSize, out uint returned, IntPtr overlapped);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetVolumePathNameW(string fileName, StringBuilder volumePath, uint length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int GetVolumeNameForVolumeMountPointW(string mountPoint, StringBuilder volumeName, uint length);

        [DllImport("kernel32.dll")]
        private static extern int CloseHandle(IntPtr handle);

        private const uint FILE_SHARE_READ_WRITE = 3, OPEN_EXISTING = 3;
        private const uint IOCTL_STORAGE_GET_DEVICE_NUMBER = 0x002D1080;
        private const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x002D1400;
        private const uint IOCTL_DISK_PERFORMANCE = 0x00070020;

        // STORAGE_PROPERTY_ID
        private const int StorageDeviceSeekPenaltyProperty = 7;
        private const int StorageDeviceProtocolSpecificProperty = 50;
        private const int StorageDeviceTemperatureProperty = 52;

        #endregion

        /// <summary>Finds the drive that holds this folder and tries everything once. Does nothing the next time.</summary>
        public void Open(string folder)
        {
            if (_opened) return;
            _opened = true;
            try
            {
                if (!OpenDrive(folder)) { _givenUp = true; return; }
                Label = DriveKind() + Letter(folder);
                _speedFailed = false;
                MeasureSpeed();
                ResetSpeed();
                ReadTemperature();
                // A drive that can't answer now won't later. Asking again is only for one that has worked.
                if (Celsius < 0f) GiveUp();
            }
            catch (Exception ex)
            {
                Status = ex.Message;
                GiveUp();
            }
        }

        /// <summary>Works out the speeds since the last call.</summary>
        public void MeasureSpeed()
        {
            if (_speedFailed) return;
            long* data = stackalloc long[11]; // DISK_PERFORMANCE starts with the bytes read and the bytes written so far
            if (DeviceIoControl(_drive, IOCTL_DISK_PERFORMANCE, null, 0, data, 88, out uint returned, IntPtr.Zero) == 0 || returned < 16)
            {
                _speedFailed = true;
                ResetSpeed();
                CloseIfDone();
                return;
            }
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double seconds = (now - _lastStamp) / (double)System.Diagnostics.Stopwatch.Frequency;
            if (_lastStamp != 0 && seconds < 0.2) return;
            if (_lastStamp != 0)
            {
                ReadSpeed = Speed(data[0] - _lastRead, seconds);
                WriteSpeed = Speed(data[1] - _lastWritten, seconds);
            }
            _lastRead = data[0];
            _lastWritten = data[1];
            _lastStamp = now;
        }

        /// <summary>Start afresh, so a pause isn't averaged into the next reading.</summary>
        public void ResetSpeed()
        {
            _lastStamp = 0;
            ReadSpeed = WriteSpeed = -1f;
        }

        // The same MB as in Task Manager.
        private static float Speed(long bytes, double seconds) => (float)(Math.Max(0L, bytes) / seconds / (1024.0 * 1024.0));

        public void ReadTemperature()
        {
            if (_givenUp) return;
            float celsius = -1f;
            if (_source != Source.NvmeHealthLog)
            {
                celsius = AskWindows();
                if (celsius >= 0f) _source = Source.Windows;
            }
            // Some NVMe drives refuse the general question but do answer with their health log.
            if (celsius < 0f && _source != Source.Windows)
            {
                celsius = AskNvme();
                if (celsius >= 0f) _source = Source.NvmeHealthLog;
            }

            if (celsius >= 0f)
            {
                _failures = 0;
                Celsius = celsius;
                Status = _source == Source.Windows ? "read from Windows" : "read from the NVMe health log";
                return;
            }
            if (_source == Source.Unknown || ++_failures >= MaxFailures) GiveUp();
        }

        private void GiveUp()
        {
            _givenUp = true;
            Celsius = -1f;
            CloseIfDone();
        }

        private void CloseIfDone()
        {
            if (_givenUp && _speedFailed) Close();
        }

        private bool OpenDrive(string folder)
        {
            // Goes through the volume's own name, so a drive mounted as a folder works too.
            var path = new StringBuilder(1024);
            if (GetVolumePathNameW(folder, path, (uint)path.Capacity) == 0) return Failed("finding the volume");
            string mount = path.ToString();
            var name = new StringBuilder(128);
            if (GetVolumeNameForVolumeMountPointW(mount, name, (uint)name.Capacity) == 0) return Failed("naming the volume");

            IntPtr volume = CreateFileW(name.ToString().TrimEnd('\\'), 0, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            if (volume == Invalid) return Failed("opening the volume");
            int* number = stackalloc int[3]; // STORAGE_DEVICE_NUMBER: device type, device number, partition number
            int ok = DeviceIoControl(volume, IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0, number, 12, out _, IntPtr.Zero);
            if (ok == 0) Failed("finding the drive");
            CloseHandle(volume);
            if (ok == 0) return false;

            _drive = CreateFileW(@"\\.\PhysicalDrive" + number[1], 0, FILE_SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            return _drive != Invalid || Failed("opening the drive");
        }

        private bool Failed(string step)
        {
            Status = step + " failed, error " + Marshal.GetLastWin32Error();
            return false;
        }

        private static string Letter(string folder)
        {
            return folder.Length > 1 && folder[1] == ':' ? " " + char.ToUpperInvariant(folder[0]) + ":" : "";
        }

        private string DriveKind()
        {
            byte* buffer = stackalloc byte[BufferSize];
            // DEVICE_SEEK_PENALTY_DESCRIPTOR: version, size, then one byte that is 0 on an SSD.
            if (!Query(buffer, StorageDeviceSeekPenaltyProperty, 12, out uint returned) || returned < 9) return "Drive";
            return buffer[8] == 0 ? "SSD" : "HDD";
        }

        private float AskWindows()
        {
            byte* buffer = stackalloc byte[BufferSize];
            if (!Query(buffer, StorageDeviceTemperatureProperty, 12, out uint returned))
            {
                Failed("temperature query");
                return -1f;
            }
            Status = "the drive reports no temperature";
            // STORAGE_TEMPERATURE_DATA_DESCRIPTOR: 24 bytes, with the sensor count at 12, then 16 bytes per sensor.
            if (returned < 24) return -1f;
            int sensors = Math.Min(*(ushort*)(buffer + 12), (int)(returned - 24) / 16);
            for (int i = 0; i < sensors; i++)
            {
                // The first is the drive's overall temperature. Unused ones hold a nonsense value.
                short celsius = *(short*)(buffer + 24 + i * 16 + 2);
                if (Plausible(celsius)) return celsius;
            }
            return -1f;
        }

        private float AskNvme()
        {
            const int header = 8, protocol = 40, log = 512;
            byte* buffer = stackalloc byte[BufferSize];
            int* data = (int*)(buffer + header); // STORAGE_PROTOCOL_SPECIFIC_DATA
            for (int i = 0; i < protocol / 4; i++) data[i] = 0;
            data[0] = 3;        // ProtocolTypeNvme
            data[1] = 2;        // NVMeDataTypeLogPage
            data[2] = 2;        // the SMART / health log
            data[4] = protocol; // where the log goes, counted from here
            data[5] = log;
            if (!Query(buffer, StorageDeviceProtocolSpecificProperty, header + protocol + log, out uint returned)) return -1f;
            uint offset = (uint)data[4];
            if (offset < protocol || offset > BufferSize - header - 3 || header + offset + 3 > returned) return -1f;
            byte* health = buffer + header + offset;
            int celsius = (health[1] | health[2] << 8) - 273; // kept in kelvin
            return Plausible(celsius) ? celsius : -1f;
        }

        /// <summary>Asks one question. The answer replaces it in the same buffer.</summary>
        private bool Query(byte* buffer, int property, uint inputSize, out uint returned)
        {
            ((int*)buffer)[0] = property;
            ((int*)buffer)[1] = 0; // PropertyStandardQuery
            if (inputSize == 12) ((int*)buffer)[2] = 0;
            return DeviceIoControl(_drive, IOCTL_STORAGE_QUERY_PROPERTY, buffer, inputSize, buffer, BufferSize, out returned, IntPtr.Zero) != 0;
        }

        private static bool Plausible(int celsius) => celsius > 0 && celsius <= 120;

        private void Close()
        {
            if (_drive != Invalid) CloseHandle(_drive);
            _drive = Invalid;
        }

        public void Dispose()
        {
            _givenUp = _speedFailed = true;
            Close();
        }
    }
}

#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using GHelper.Input;
using Microsoft.Win32.SafeHandles;

namespace GHelper.Peripherals.Mouse.Models.Daxi;

/// <summary>
/// Direct hardware controller for the Daxi MX Pro 1 (2.4GHz USB receiver VID_276D:1902 and Bluetooth VID_32C2:0012)
/// over its vendor HID Feature/Input collection (UsagePage 0xFFBB, Usage 0x0001, ReportID 0xBB).
/// Implements the complete 3-stage vendor protocol (0x00 challenge-response unlock handshake, 0x01 device info query,
/// and 0x02 button redirect mask with 200ms wireless settle timing) across all connected 0xFFBB endpoints,
/// while receiving 0xBB 0x03 / 0x04 input reports via Windows RawInput (WM_INPUT).
/// </summary>
internal sealed class DaxiHardware : IDisposable
{
    internal const ushort VendorUsagePage = 0xFFBB;
    internal const ushort VendorUsage = 0x0001;
    internal const byte ReportId = 0xBB;

    private const byte CmdHandshake = 0x00;
    private const byte CmdGetInfo = 0x01;
    private const byte CmdSetButtonMask = 0x02;
    private const byte EventWakeup = 0x03;
    private const byte EventButtonState = 0x04;

    private const uint NameCommand = 0x20000007;
    private const uint InfoCommand = 0x2000000b;
    private const uint FileShareReadWrite = 3u;
    private const uint OpenExisting = 3u;
    private const uint FileFlagOverlapped = 0x40000000u;

    // Never mask Bit 0 (Left Click) or Bit 1 (Right Click) so primary clicks always work natively in hardware.
    internal const ushort SafeInterceptAllMask = 0xFFFC;

    [StructLayout(LayoutKind.Sequential)]
    private struct HidpCaps
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawDeviceListItem
    {
        public IntPtr Handle;
        public uint Type;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct RawRidDeviceInfo
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Type;
        [FieldOffset(20)] public ushort UsagePage;
        [FieldOffset(22)] public ushort Usage;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList([Out] RawDeviceListItem[]? list, ref uint count, uint size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, StringBuilder? data, ref uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", SetLastError = true)]
    private static extern uint GetRawRidDeviceInfo(IntPtr device, uint command, ref RawRidDeviceInfo info, ref uint size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("hid.dll")]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps caps);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetFeature(SafeFileHandle handle, byte[] buffer, int length);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetFeature(SafeFileHandle handle, byte[] buffer, int length);

    private sealed class VendorEndpoint
    {
        public required string DevicePath { get; init; }
        public IntPtr RawHandle { get; set; }
        public required string TransportLabel { get; init; }
        public int FeatureReportLength { get; set; } = 8;
        public bool Unlocked;
        public byte ModelId;
        public byte FirmwareVersion;
        public bool HasConfirmedMask;
        public ushort ConfirmedMask;
        public ushort HeldButtons;
    }

    private readonly object _sync = new();
    private readonly object _ioLock = new();
    private readonly Dictionary<string, VendorEndpoint> _endpoints = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<bool, string>? _onStatusChanged;
    private readonly Action? _onEndpointsChanged;

    private ushort _desiredMask;
    private ushort _confirmedMask;
    private ushort _standaloneHeldButtons;
    private int _applyVersion;
    private int _workerRunning;
    private int _pendingWakeHandshake;
    private int _pendingForceWrite;
    private long _lastIdleCheckTickMs;
    private bool _enabled;
    private bool _disposed;

    internal bool IsConnected
    {
        get
        {
            lock (_sync)
            {
                return _endpoints.Count > 0;
            }
        }
    }

    internal bool HasUnlockedEndpoint
    {
        get
        {
            lock (_sync)
            {
                return _endpoints.Values.Any(e => e.Unlocked);
            }
        }
    }

    internal bool HasConfirmedEndpoint
    {
        get
        {
            lock (_sync)
                return _endpoints.Values.Any(e => e.Unlocked && e.HasConfirmedMask && e.ConfirmedMask == _desiredMask);
        }
    }

    internal IntPtr RawDeviceHandle
    {
        get
        {
            lock (_sync)
            {
                var unlocked = _endpoints.Values.FirstOrDefault(e => e.Unlocked && e.RawHandle != IntPtr.Zero);
                return unlocked?.RawHandle ?? _endpoints.Values.FirstOrDefault()?.RawHandle ?? IntPtr.Zero;
            }
        }
    }

    internal IReadOnlyList<IntPtr> RawDeviceHandles
    {
        get
        {
            lock (_sync)
            {
                return _endpoints.Values
                    .Where(e => e.RawHandle != IntPtr.Zero)
                    .Select(e => e.RawHandle)
                    .ToList();
            }
        }
    }

    internal int EndpointCount
    {
        get
        {
            lock (_sync)
            {
                return _endpoints.Count;
            }
        }
    }

    internal string ConnectedTransportsSummary
    {
        get
        {
            lock (_sync)
            {
                var active = _endpoints.Values.Where(e => e.Unlocked).Select(e => e.TransportLabel).Distinct(StringComparer.Ordinal).ToList();
                if (active.Count > 0)
                    return string.Join(" + ", active);
                return string.Join(" + ", _endpoints.Values.Select(e => e.TransportLabel).Distinct(StringComparer.Ordinal));
            }
        }
    }

    internal ushort CurrentMask => _desiredMask;
    internal ushort ConfirmedMask => _confirmedMask;

    internal void Enable() { lock (_sync) { if (!_disposed) _enabled = true; } }

    internal DaxiHardware(
        Action<bool, string>? onStatusChanged = null,
        Action? onEndpointsChanged = null)
    {
        _onStatusChanged = onStatusChanged;
        _onEndpointsChanged = onEndpointsChanged;
    }

    internal static byte ComputeChecksum(ReadOnlySpan<byte> packet)
    {
        byte c = 0x12;
        for (int i = 1; i < 7 && i < packet.Length - 1; i++)
            c ^= packet[i];
        return c;
    }

    internal static bool VerifyChecksum(ReadOnlySpan<byte> packet) =>
        packet.Length >= 8 && packet[0] == ReportId && ComputeChecksum(packet) == packet[7];

    internal static (byte Expected5, byte Expected6) ComputeHandshakeResponse(byte r1, byte r2)
    {
        byte expected5 = (byte)(unchecked((byte)(r2 + r1)) ^ 0x55);
        byte expected6 = (byte)(unchecked((byte)(r2 + expected5)) ^ 0x11);
        return (expected5, expected6);
    }

    internal static byte[] BuildHandshakePacket(byte r1, byte r2, int reportLength = 8)
    {
        int len = Math.Max(8, reportLength);
        byte[] packet = new byte[len];
        packet[0] = ReportId;
        packet[1] = CmdHandshake;
        packet[2] = 0x01;
        packet[3] = 0x02;
        packet[4] = 0x03;
        packet[5] = r1;
        packet[6] = r2;
        packet[len - 1] = ComputeChecksumForLength(packet, len);
        return packet;
    }

    internal static byte[] BuildGetInfoPacket(int reportLength = 8)
    {
        int len = Math.Max(8, reportLength);
        byte[] packet = new byte[len];
        packet[0] = ReportId;
        packet[1] = CmdGetInfo;
        packet[len - 1] = ComputeChecksumForLength(packet, len);
        return packet;
    }

    internal static byte[] BuildSetMaskPacket(ushort mask, int reportLength = 8)
    {
        int len = Math.Max(8, reportLength);
        ushort safeMask = (ushort)(mask & SafeInterceptAllMask);
        byte[] packet = new byte[len];
        packet[0] = ReportId;
        packet[1] = CmdSetButtonMask;
        packet[2] = 0x00;
        packet[3] = 0x00;
        packet[4] = (byte)(safeMask & 0xFF);
        packet[5] = (byte)((safeMask >> 8) & 0xFF);
        packet[6] = 0x00;
        packet[len - 1] = ComputeChecksumForLength(packet, len);
        return packet;
    }

    private static byte ComputeChecksumForLength(ReadOnlySpan<byte> packet, int length)
    {
        byte c = 0x12;
        for (int i = 1; i < length - 1; i++)
            c ^= packet[i];
        return c;
    }

    internal static ushort ComputeMaskForBindings(IEnumerable<Slot> bindings, bool active, bool identifying)
    {
        if (identifying)
            return SafeInterceptAllMask;
        if (!active)
            return 0;

        ushort mask = 0;
        foreach (var s in bindings)
        {
            if (!s.Enabled || s.Action == "None" || !s.Replace)
                continue;

            ushort bit = TriggerToHardwareBit(s.Trigger);
            mask |= bit;
        }

        return (ushort)(mask & SafeInterceptAllMask);
    }

    internal static ushort ComputeRoutingMask(ProfileDocument document, UserProfile activeProfile, bool active, bool identifying)
    {
        ushort mask = ComputeMaskForBindings(activeProfile.Bindings, active, identifying);
        if (!active || identifying)
            return mask;

        // Keep controls with a known native replay stable across profiles. This avoids
        // a race between a cursor transition and the asynchronous firmware mask update,
        // without installing a global hook that could swallow another mouse's click.
        // It also delivers "keep original + custom action" assignments in direct mode.
        // Extra has no standard hook event; its native replay is Show Desktop.
        const ushort replayable = 0x0004 | 0x0008 | 0x0010 | 0x0100 | 0x0200 | 0x0400;
        foreach (var binding in document.Profiles.SelectMany(p => p.Bindings))
            if (binding.Enabled && binding.Action != "None")
                mask |= (ushort)(TriggerToHardwareBit(binding.Trigger) & replayable);

        return mask;
    }

    internal static ushort TriggerToHardwareBit(string? trigger) => trigger switch
    {
        "Mouse:Middle" or "Hw:0004" => 0x0004,
        "Mouse:X1" or "Hw:0008" => 0x0008,
        "Mouse:X2" or "Hw:0010" => 0x0010,
        "Hw:0020" => 0x0020,
        "Hw:0040" => 0x0040,
        "Hw:0080" => 0x0080,
        "Mouse:TiltRight" or "Hw:0100" => 0x0100,
        "Mouse:TiltLeft" or "Hw:0200" => 0x0200,
        "Hw:0400" => 0x0400,
        not null when trigger.StartsWith("Hw:", StringComparison.Ordinal)
            && ushort.TryParse(trigger.AsSpan(3), System.Globalization.NumberStyles.HexNumber, null, out ushort bit)
            => (ushort)(bit & SafeInterceptAllMask),
        _ => 0
    };

    internal static string HardwareBitToCanonicalTrigger(ushort bit) => bit switch
    {
        0x0004 => "Mouse:Middle",
        0x0008 => "Mouse:X1",
        0x0010 => "Mouse:X2",
        0x0100 => "Hw:0100",
        0x0200 => "Hw:0200",
        _ => $"Hw:{bit:X4}"
    };

    internal static bool IsVendorSoftwareRunning()
    {
        try
        {
            foreach (string name in new[] { "MAssistant", "dh_service" })
            {
                var processes = Process.GetProcessesByName(name);
                bool found = processes.Length > 0;
                foreach (var process in processes) process.Dispose();
                if (found) return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static bool StopVendorSoftware()
    {
        bool stoppedAny = false;
        foreach (string procName in new[] { "MAssistant", "dh_service" })
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    using (p)
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(1500);
                        stoppedAny = true;
                    }
                }
            }
            catch
            {
            }
        }
        return stoppedAny;
    }

    internal void DisableDirectHardware()
    {
        lock (_sync)
        {
            _enabled = false;
            _endpoints.Clear();
            _confirmedMask = 0;
            _standaloneHeldButtons = 0;
            _applyVersion++;
        }
    }

    internal bool Discover(bool enableSync = true)
    {
        if (_disposed)
            return false;

        var discovered = EnumerateVendorCollections();
        lock (_sync)
        {
            if (_disposed) return false;
            _enabled = enableSync;
            var seenPaths = new HashSet<string>(discovered.Select(d => d.Path), StringComparer.OrdinalIgnoreCase);
            foreach (string stale in _endpoints.Keys.Where(k => !seenPaths.Contains(k)).ToList())
                _endpoints.Remove(stale);

            foreach (var item in discovered)
            {
                if (_endpoints.TryGetValue(item.Path, out var existing))
                {
                    bool handleChanged = existing.RawHandle != item.RawHandle;
                    existing.RawHandle = item.RawHandle;
                    if (item.FeatureLen >= 8)
                        existing.FeatureReportLength = item.FeatureLen;
                    if (handleChanged)
                    {
                        existing.Unlocked = false;
                        existing.HasConfirmedMask = false;
                        existing.HeldButtons = 0;
                    }
                }
                else
                {
                    _endpoints[item.Path] = new VendorEndpoint
                    {
                        DevicePath = item.Path,
                        RawHandle = item.RawHandle,
                        TransportLabel = ClassifyTransport(item.Path),
                        FeatureReportLength = item.FeatureLen >= 8 ? item.FeatureLen : 8
                    };
                }
            }

            _standaloneHeldButtons = 0;
        }

        return discovered.Count > 0;
    }

    private static string ClassifyTransport(string path)
    {
        if (path.Contains("32C2", StringComparison.OrdinalIgnoreCase)
            || path.Contains("{00001812-", StringComparison.OrdinalIgnoreCase))
        {
            return "Bluetooth";
        }
        if (path.Contains("276D", StringComparison.OrdinalIgnoreCase))
            return "2.4GHz";
        return "USB/HID";
    }

    private static List<(string Path, IntPtr RawHandle, int FeatureLen)> EnumerateVendorCollections()
    {
        List<(string Path, IntPtr RawHandle, int FeatureLen)> results = [];
        uint count = 0;
        uint itemSize = (uint)Marshal.SizeOf<RawDeviceListItem>();
        if (GetRawInputDeviceList(null, ref count, itemSize) == uint.MaxValue || count == 0)
            return results;

        uint capacity = count + 8;
        var list = new RawDeviceListItem[capacity];
        uint received = GetRawInputDeviceList(list, ref capacity, itemSize);
        if (received == uint.MaxValue)
            return results;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < received; i++)
        {
            var d = list[i];
            if (d.Type != 2)
                continue;

            uint chars = 0;
            if (GetRawInputDeviceInfo(d.Handle, NameCommand, null, ref chars) == uint.MaxValue || chars == 0)
                continue;

            var sb = new StringBuilder((int)chars + 4);
            if (GetRawInputDeviceInfo(d.Handle, NameCommand, sb, ref chars) == uint.MaxValue)
                continue;

            string candidatePath = sb.ToString();
            if (string.IsNullOrWhiteSpace(candidatePath))
                continue;

            bool matchedByRid = false;
            bool ridSucceeded = false;
            uint infoSize = (uint)Marshal.SizeOf<RawRidDeviceInfo>();
            var ridInfo = new RawRidDeviceInfo { Size = infoSize };
            if (GetRawRidDeviceInfo(d.Handle, InfoCommand, ref ridInfo, ref infoSize) != uint.MaxValue)
            {
                ridSucceeded = true;
                matchedByRid = ridInfo.UsagePage == VendorUsagePage && ridInfo.Usage == VendorUsage;
            }

            if (ridSucceeded && !matchedByRid)
                continue;

            int featLen = QueryMatchingFeatureLength(candidatePath);
            if (featLen >= 8 || matchedByRid)
            {
                if (seen.Add(candidatePath))
                    results.Add((candidatePath, d.Handle, featLen >= 8 ? featLen : 8));
            }
        }

        return results;
    }

    private static int QueryMatchingFeatureLength(string devicePath)
    {
        using SafeFileHandle fh = OpenVendorHandle(devicePath);
        if (fh.IsInvalid)
            return 0;

        if (!HidD_GetPreparsedData(fh, out IntPtr pp))
            return 0;

        try
        {
            if (HidP_GetCaps(pp, out var caps) == 0x00110000
                && caps.UsagePage == VendorUsagePage
                && caps.Usage == VendorUsage
                && caps.FeatureReportByteLength >= 8)
            {
                return caps.FeatureReportByteLength;
            }
            return 0;
        }
        finally
        {
            HidD_FreePreparsedData(pp);
        }
    }

    /// <summary>
    /// Matches AMLIB.dll's am_openDevice(path, mode=0): opens the vendor HID collection with metadata/feature access (0u)
    /// and FILE_SHARE_READ | FILE_SHARE_WRITE so we never interfere with Windows RawInput (WM_INPUT) report delivery.
    /// </summary>
    private static SafeFileHandle OpenVendorHandle(string path)
    {
        SafeFileHandle fh = CreateFileW(path, 0u, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0u, IntPtr.Zero);
        if (fh.IsInvalid)
            fh = CreateFileW(path, 0u, FileShareReadWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero);
        if (fh.IsInvalid)
            fh = CreateFileW(path, 0xC0000000u, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0u, IntPtr.Zero);
        return fh;
    }

    internal void ResetHeldState()
    {
        lock (_sync)
        {
            _standaloneHeldButtons = 0;
            foreach (var ep in _endpoints.Values)
                ep.HeldButtons = 0;
        }
    }

    internal void SetButtonMaskAsync(ushort mask, bool force = false)
    {
        if (_disposed)
            return;

        ushort safe = (ushort)(mask & SafeInterceptAllMask);
        lock (_sync)
        {
            bool anyUnlocked = _endpoints.Values.Any(e => e.Unlocked);
            bool allUnlockedConfirmed = anyUnlocked
                && _endpoints.Values.Where(e => e.Unlocked).All(e => e.HasConfirmedMask && e.ConfirmedMask == safe);

            if (!force && _desiredMask == safe && _confirmedMask == safe && allUnlockedConfirmed)
                return;

            _desiredMask = safe;
            _applyVersion++;
            if (force)
                Interlocked.Exchange(ref _pendingForceWrite, 1);
        }

        ScheduleHardwareWorker();
    }

    internal void ReapplyMaskOnWake()
    {
        if (_disposed || !_enabled)
            return;

        lock (_sync)
        {
            _confirmedMask = 0;
            _standaloneHeldButtons = 0;
            foreach (var ep in _endpoints.Values)
            {
                ep.Unlocked = false;
                ep.HasConfirmedMask = false;
                ep.HeldButtons = 0;
            }
            _applyVersion++;
        }

        Interlocked.Exchange(ref _pendingWakeHandshake, 1);
        Interlocked.Exchange(ref _pendingForceWrite, 1);
        ScheduleHardwareWorker();
    }

    /// <summary>
    /// Triggered asynchronously when mouse input resumes after >=3 seconds of silence.
    /// Catches Bluetooth LE mice that reconnected or reset their MCU state during BLE idle sleep without emitting 0xBB 0x03.
    /// </summary>
    internal void NotifyActivityAfterIdle()
    {
        if (_disposed || !_enabled)
            return;

        long now = Environment.TickCount64;
        long prev = Interlocked.Read(ref _lastIdleCheckTickMs);
        if (now - prev < 2500)
            return;
        Interlocked.Exchange(ref _lastIdleCheckTickMs, now);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (_disposed || !_enabled)
                return;

            // Check if a new 0xFFBB collection (such as waking Bluetooth Col05) appeared or if no endpoint is currently unlocked.
            var discovered = EnumerateVendorCollections();
            bool endpointsAddedOrChanged = false;
            bool needSync = false;

            lock (_sync)
            {
                foreach (var item in discovered)
                {
                    if (!_endpoints.TryGetValue(item.Path, out var existing))
                    {
                        _endpoints[item.Path] = new VendorEndpoint
                        {
                            DevicePath = item.Path,
                            RawHandle = item.RawHandle,
                            TransportLabel = ClassifyTransport(item.Path),
                            FeatureReportLength = item.FeatureLen >= 8 ? item.FeatureLen : 8
                        };
                        endpointsAddedOrChanged = true;
                        needSync = true;
                    }
                    else if (existing.RawHandle != item.RawHandle)
                    {
                        existing.RawHandle = item.RawHandle;
                        existing.Unlocked = false;
                        existing.HasConfirmedMask = false;
                        endpointsAddedOrChanged = true;
                        needSync = true;
                    }
                    else if (!existing.Unlocked || (!existing.HasConfirmedMask && _desiredMask != 0))
                    {
                        needSync = true;
                    }
                }

                if (needSync)
                    _applyVersion++;
            }

            if (endpointsAddedOrChanged)
                _onEndpointsChanged?.Invoke();

            if (needSync)
            {
                Interlocked.Exchange(ref _pendingForceWrite, 1);
                ScheduleHardwareWorker();
            }
            else
            {
                // Even if previously unlocked, verify the awake endpoint didn't reset its feature state to 0x00 during BLE idle sleep.
                VerifyAwakeEndpointMaskStillIntact();
            }
        });
    }

    private void VerifyAwakeEndpointMaskStillIntact()
    {
        List<VendorEndpoint> snapshot;
        ushort expectedMask;
        lock (_sync)
        {
            expectedMask = _desiredMask;
            if (expectedMask == 0)
                return;
            snapshot = _endpoints.Values.Where(e => e.Unlocked).ToList();
        }

        if (snapshot.Count == 0)
            return;

        if (!Monitor.TryEnter(_ioLock))
            return;

        try
        {
            foreach (var ep in snapshot)
            {
                using SafeFileHandle fh = OpenVendorHandle(ep.DevicePath);
                if (fh.IsInvalid)
                {
                    lock (_sync)
                    {
                        ep.Unlocked = false;
                        ep.HasConfirmedMask = false;
                    }
                    continue;
                }

                int len = Math.Max(8, ep.FeatureReportLength);
                byte[] resp = new byte[len];
                resp[0] = ReportId;
                if (HidD_GetFeature(fh, resp, len))
                {
                    // If firmware reset to 0x00 (locked/reset) or mask bytes [4..5] no longer match expectedMask when cmd==0x02:
                    bool lostUnlock = resp[1] == 0x00 && resp[2] == 0x00;
                    bool maskMismatch = (resp[1] & 0x7F) == CmdSetButtonMask
                        && ((resp[4] | (resp[5] << 8)) != expectedMask);

                    if (lostUnlock || maskMismatch)
                    {
                        lock (_sync)
                        {
                            if (lostUnlock)
                                ep.Unlocked = false;
                            ep.HasConfirmedMask = false;
                            _applyVersion++;
                        }
                        Interlocked.Exchange(ref _pendingForceWrite, 1);
                        ScheduleHardwareWorker();
                        return;
                    }
                }
            }
        }
        finally
        {
            Monitor.Exit(_ioLock);
        }
    }

    private void ScheduleHardwareWorker()
    {
        if (_disposed || !_enabled)
            return;

        if (Interlocked.CompareExchange(ref _workerRunning, 1, 0) == 0)
        {
            ThreadPool.QueueUserWorkItem(_ => RunSerializedHardwareWorker());
        }
    }

    private void RunSerializedHardwareWorker()
    {
        int processedVersion = -1;
        try
        {
            lock (_ioLock)
            {
                while (!_disposed && _enabled)
                {
                    if (Interlocked.Exchange(ref _pendingWakeHandshake, 0) != 0)
                    {
                        // Match AMLIB.dll WakeThread_1003BBB0: allow wireless/BLE link 200ms to stabilize on wake before handshake.
                        Thread.Sleep(200);
                    }

                    int startVersion;
                    ushort mask;
                    bool force = Interlocked.Exchange(ref _pendingForceWrite, 0) != 0;
                    List<VendorEndpoint> targets;

                    lock (_sync)
                    {
                        if (_disposed || !_enabled)
                            return;
                        startVersion = _applyVersion;
                        processedVersion = startVersion;
                        mask = _desiredMask;
                        targets = [.. _endpoints.Values];
                    }

                    bool anyConfirmedThisPass = false;
                    foreach (var ep in targets)
                    {
                        if (_disposed || !_enabled)
                            return;

                        if (SyncSingleEndpoint(ep, mask, force, startVersion))
                            anyConfirmedThisPass = true;
                    }

                    if (anyConfirmedThisPass)
                    {
                        lock (_sync)
                        {
                            if (startVersion == _applyVersion)
                                _confirmedMask = mask;
                        }
                    }
                    else if (mask == 0)
                    {
                        lock (_sync)
                        {
                            if (startVersion == _applyVersion && _endpoints.Values.All(e => !e.Unlocked))
                                _confirmedMask = 0;
                        }
                    }

                    if (!anyConfirmedThisPass && targets.Count > 0)
                        _onStatusChanged?.Invoke(false, "The mouse has not confirmed button redirection. Wake or reconnect the mouse, then select Refresh.");

                    lock (_sync)
                    {
                        if (startVersion == _applyVersion && _pendingWakeHandshake == 0 && _pendingForceWrite == 0)
                            break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _onStatusChanged?.Invoke(false, "Hardware synchronization failed: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _workerRunning, 0);
            // Guard against a race where _applyVersion incremented right as we exited
            bool rerun = false;
            lock (_sync)
            {
                if (!_disposed && _enabled && (_applyVersion != processedVersion || _pendingWakeHandshake != 0 || _pendingForceWrite != 0))
                    rerun = true;
            }
            if (rerun)
                ScheduleHardwareWorker();
        }
    }

    private bool SyncSingleEndpoint(VendorEndpoint ep, ushort mask, bool force, int expectedVersion)
    {
        bool alreadyUnlocked;
        bool alreadyConfirmed;
        int featLen;

        lock (_sync)
        {
            alreadyUnlocked = ep.Unlocked;
            alreadyConfirmed = ep.HasConfirmedMask && ep.ConfirmedMask == mask;
            featLen = Math.Max(8, ep.FeatureReportLength);
        }

        if (!force && alreadyUnlocked && alreadyConfirmed)
            return true;

        using SafeFileHandle fh = OpenVendorHandle(ep.DevicePath);
        if (fh.IsInvalid)
        {
            lock (_sync)
            {
                ep.Unlocked = false;
                ep.HasConfirmedMask = false;
            }
            return false;
        }

        // Stage 1 & 2: Exact AMLIB.dll Loyal_Discovery_Handshake (Cmd 0x00 challenge-response + Cmd 0x01 GetInfo)
        if (!alreadyUnlocked)
        {
            if (!PerformLoyalHandshake(fh, featLen, out byte modelId, out byte fwVer))
            {
                lock (_sync)
                {
                    ep.Unlocked = false;
                    ep.HasConfirmedMask = false;
                }
                return false;
            }

            lock (_sync)
            {
                ep.Unlocked = true;
                ep.ModelId = modelId;
                ep.FirmwareVersion = fwVer;
            }
        }

        // Check if a newer mask was requested while handshake was running; if so, apply the newest _desiredMask immediately!
        ushort latestMask = mask;
        lock (_sync)
        {
            if (_applyVersion != expectedVersion)
                latestMask = _desiredMask;
        }

        // Stage 3: Exact AMLIB.dll Loyal_SetButtonMask (Cmd 0x02 + 200ms settle + busy poll + cmd echo verification)
        byte[] maskCmd = BuildSetMaskPacket(latestMask, featLen);
        if (!LoyalSendCommand(fh, maskCmd, featLen, out _))
        {
            // Retry once with fresh handshake in case the wireless mouse slept & reset since our last command
            if (!PerformLoyalHandshake(fh, featLen, out byte modelId, out byte fwVer))
            {
                lock (_sync)
                {
                    ep.Unlocked = false;
                    ep.HasConfirmedMask = false;
                }
                return false;
            }

            lock (_sync)
            {
                ep.Unlocked = true;
                ep.ModelId = modelId;
                ep.FirmwareVersion = fwVer;
                latestMask = _desiredMask;
            }

            maskCmd = BuildSetMaskPacket(latestMask, featLen);
            if (!LoyalSendCommand(fh, maskCmd, featLen, out _))
                return false;
        }

        lock (_sync)
        {
            ep.ConfirmedMask = latestMask;
            ep.HasConfirmedMask = true;
            _confirmedMask = latestMask;
        }

        _onStatusChanged?.Invoke(true, $"Direct hardware active ({ep.TransportLabel}, model {ep.ModelId}, mask 0x{latestMask:X4})");
        return true;
    }

    /// <summary>
    /// Exact implementation of AMLIB.dll Loyal_Discovery_Handshake (0x100343B0..0x10034590):
    /// Unlocks vendor command mode on the mouse MCU via Cmd 0x00 challenge-response and queries Cmd 0x01 GetInfo.
    /// Also distinguishes a real, awake wireless mouse from an idle/unpaired USB dongle echoing its host buffer.
    /// </summary>
    private bool PerformLoyalHandshake(SafeFileHandle fh, int featLen, out byte modelId, out byte fwVersion)
    {
        modelId = 0;
        fwVersion = 0;

        byte r1 = (byte)Random.Shared.Next(1, 255);
        byte r2 = (byte)Random.Shared.Next(1, 255);
        var (expected5, expected6) = ComputeHandshakeResponse(r1, r2);
        while (expected5 == r1 && expected6 == r2)
        {
            r2 = (byte)((r2 % 254) + 1);
            (expected5, expected6) = ComputeHandshakeResponse(r1, r2);
        }
        byte[] handshakeCmd = BuildHandshakePacket(r1, r2, featLen);

        byte[] probe = new byte[featLen];
        probe[0] = ReportId;
        if (!HidD_GetFeature(fh, probe, featLen))
            return false;

        if ((probe[1] & 0x80) != 0)
        {
            Thread.Sleep(110);
            probe[0] = ReportId;
            if (HidD_GetFeature(fh, probe, featLen) && (probe[1] & 0x80) != 0)
            {
                _ = HidD_SetFeature(fh, handshakeCmd, featLen);
                Thread.Sleep(120);
            }
        }

        probe[0] = ReportId;
        if (!HidD_GetFeature(fh, probe, featLen))
            return false;

        if (probe[1] == 0x80)
        {
            Thread.Sleep(120);
            probe[0] = ReportId;
            if (!HidD_GetFeature(fh, probe, featLen))
                return false;
        }

        // AMLIB.dll 100344D5: if probe[1] == 0x00 && probe[2] == 0x01, MCU already unlocked; otherwise run challenge-response!
        bool alreadyUnlockedAck = false;
        if (!(probe[1] == 0x00 && probe[2] == 0x01))
        {
            if (!LoyalSendCommand(fh, handshakeCmd, featLen, out byte[] hsResp))
                return false;

            bool challengePassed = hsResp[5] == expected5 && hsResp[6] == expected6;
            alreadyUnlockedAck = hsResp[1] == 0x00
                && hsResp[2] == 0x01
                && !(hsResp[3] == 0x02 && hsResp[4] == 0x03 && hsResp[5] == r1 && hsResp[6] == r2);

            if (!challengePassed && !alreadyUnlockedAck)
                return false;

            Thread.Sleep(110);
        }

        byte[] infoCmd = BuildGetInfoPacket(featLen);
        if (!LoyalSendCommand(fh, infoCmd, featLen, out byte[] infoResp))
            return false;

        fwVersion = infoResp[3];
        modelId = infoResp[4];
        if (alreadyUnlockedAck && fwVersion == 0 && modelId == 0)
            return false;
        return true;
    }

    /// <summary>
    /// Exact implementation of AMLIB.dll am_loyal_sendCommand (0x1003AE50..0x1003B1A5):
    /// 1) Pre-polls HidD_GetFeature until busy bit 0x80 clears
    /// 2) Writes HidD_SetFeature with 0x12 XOR checksum
    /// 3) Sleeps 200ms so wireless RF / Bluetooth LE GATT round-trip completes on the mouse MCU
    /// 4) Polls HidD_GetFeature until busy bit 0x80 clears and verifies (resp[1] &amp; 0x7F) == (cmd[1] &amp; 0x7F)
    /// </summary>
    private bool LoyalSendCommand(SafeFileHandle fh, byte[] cmd, int featLen, out byte[] resp)
    {
        resp = new byte[featLen];
        byte[] pre = new byte[featLen];

        for (int wait = 0; wait < 30; wait++)
        {
            if (_disposed)
                return false;

            pre[0] = ReportId;
            if (!HidD_GetFeature(fh, pre, featLen))
                return false;

            if ((pre[1] & 0x80) == 0)
                break;

            Thread.Sleep(50);
        }

        if (!HidD_SetFeature(fh, cmd, featLen))
            return false;

        Thread.Sleep(200);

        for (int poll = 0; poll < 30; poll++)
        {
            if (_disposed)
                return false;

            resp[0] = ReportId;
            if (!HidD_GetFeature(fh, resp, featLen))
                return false;

            if ((resp[1] & 0x80) == 0)
                return (resp[1] & 0x7F) == (cmd[1] & 0x7F);

            Thread.Sleep(50);
        }

        return false;
    }

    /// <summary>
    /// Decodes an 8-byte 0xFFBB input report from the mouse hardware into pressed button / side-wheel triggers.
    /// </summary>
    internal List<string> DecodeReport(ReadOnlySpan<byte> report, out bool wokeUp, IntPtr sourceDevice = default)
    {
        wokeUp = false;
        List<string> triggers = [];

        if (report.Length < 8 || report[0] != ReportId || !VerifyChecksum(report))
            return triggers;

        byte eventType = report[1];
        if (eventType == EventWakeup)
        {
            // AMLIB.dll 100456EF: report[2] == 0x01 indicates wireless mouse woke/connected; 0x00 indicates radio sleep.
            if (report[2] == 0x01)
            {
                wokeUp = true;
            }
            else if (report[2] == 0x00)
            {
                lock (_sync)
                {
                    foreach (var ep in _endpoints.Values)
                    {
                        if (sourceDevice == IntPtr.Zero || ep.RawHandle == sourceDevice)
                        {
                            ep.Unlocked = false;
                            ep.HasConfirmedMask = false;
                            ep.HeldButtons = 0;
                        }
                    }
                    _standaloneHeldButtons = 0;
                }
            }
            return triggers;
        }

        if (eventType != EventButtonState)
            return triggers;

        ushort currentHeld = (ushort)(((report[3] << 8) | report[2]) & 0xFCFC);
        sbyte sideWheel = unchecked((sbyte)report[5]);

        ushort newlyPressed;
        bool needResync = false;
        bool unknownSourceHandle = false;
        lock (_sync)
        {
            VendorEndpoint? matchedEp = null;
            if (sourceDevice != IntPtr.Zero)
                matchedEp = _endpoints.Values.FirstOrDefault(e => e.RawHandle == sourceDevice);

            if (matchedEp != null)
            {
                newlyPressed = (ushort)(currentHeld & ~matchedEp.HeldButtons);
                matchedEp.HeldButtons = currentHeld;
                if (_enabled && (!matchedEp.Unlocked || (!matchedEp.HasConfirmedMask && _desiredMask != 0)))
                    needResync = true;
            }
            else
            {
                newlyPressed = (ushort)(currentHeld & ~_standaloneHeldButtons);
                _standaloneHeldButtons = currentHeld;
                if (_enabled && sourceDevice != IntPtr.Zero)
                    unknownSourceHandle = true;
            }
        }

        if (unknownSourceHandle)
            NotifyActivityAfterIdle();
        else if (needResync)
            ScheduleHardwareWorker();

        for (int bitIndex = 2; bitIndex < 16; bitIndex++)
        {
            if (bitIndex is 8 or 9)
                continue;

            ushort bit = (ushort)(1 << bitIndex);
            if ((newlyPressed & bit) != 0)
                triggers.Add(HardwareBitToCanonicalTrigger(bit));
        }

        if (sideWheel > 0)
            triggers.Add("Hw:0100");
        else if (sideWheel < 0)
            triggers.Add("Hw:0200");

        return triggers;
    }

    internal void RestoreFactoryState() => Reset(disposing: false);

    public void Dispose() => Reset(disposing: true);

    private void Reset(bool disposing)
    {
        if (_disposed)
            return;
        _disposed = disposing;

        List<VendorEndpoint> endpointsToReset;
        lock (_sync)
        {
            _enabled = false;
            _desiredMask = 0;
            _confirmedMask = 0;
            _applyVersion++;
            endpointsToReset = [.. _endpoints.Values];
            if (disposing) _endpoints.Clear();
            foreach (var ep in endpointsToReset)
            {
                ep.HasConfirmedMask = false;
                ep.ConfirmedMask = 0;
                ep.HeldButtons = 0;
            }
        }

        // Finish any in-flight feature write before restoring factory behavior. Otherwise
        // a worker can overwrite this reset after the application has already closed.
        lock (_ioLock)
        {
            foreach (var ep in endpointsToReset)
            {
                using SafeFileHandle fh = OpenVendorHandle(ep.DevicePath);
                if (!fh.IsInvalid)
                {
                    try
                    {
                        int len = Math.Max(8, ep.FeatureReportLength);
                        byte[] resetPacket = BuildSetMaskPacket(0x0000, len);
                        _ = HidD_SetFeature(fh, resetPacket, resetPacket.Length);
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}

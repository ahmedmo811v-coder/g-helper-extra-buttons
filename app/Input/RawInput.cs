#nullable enable
using System.Runtime.InteropServices;
using System.Text;
using GHelper.Peripherals.Mouse.Models.Daxi;

namespace GHelper.Input;

internal static class RawInput
{
    internal const int WM_INPUT = 0x00FF;
    internal const int WM_INPUT_DEVICE_CHANGE = 0x00FE;

    private const uint NameCommand = 0x20000007;
    private const uint InfoCommand = 0x2000000b;
    private const uint InputCommand = 0x10000003;
    private const uint HeaderCommand = 0x10000005;

    [StructLayout(LayoutKind.Sequential)]
    private struct Device
    {
        public IntPtr Handle;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Registration
    {
        public ushort Page;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public uint Type;
        public uint Size;
        public IntPtr Device;
        public IntPtr Parameter;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    private struct DeviceInfo
    {
        [FieldOffset(0)] public uint Size;
        [FieldOffset(4)] public uint Type;
        [FieldOffset(20)] public ushort UsagePage;
        [FieldOffset(22)] public ushort Usage;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList([Out] Device[]? list, ref uint count, uint size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, StringBuilder? data, ref uint size);

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", SetLastError = true)]
    private static extern uint GetDeviceInfo(IntPtr device, uint command, ref DeviceInfo info, ref uint size);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr raw, uint command, IntPtr data, ref uint size, uint header);

    [DllImport("user32.dll", EntryPoint = "GetRawInputData", SetLastError = true)]
    private static extern uint GetHeader(IntPtr raw, uint command, out Header data, ref uint size, uint header);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePacket
    {
        public Header Header;
        public ushort Flags;
        public ushort Padding;
        public ushort ButtonFlags;
        public short ButtonData;
        public uint RawButtons;
        public int X;
        public int Y;
        public uint Extra;
    }

    [DllImport("user32.dll", EntryPoint = "GetRawInputData", SetLastError = true)]
    private static extern uint GetMousePacket(IntPtr raw, uint command, out MousePacket data, ref uint size, uint header);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNodeW(out uint node, string id, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_Parent(out uint parent, uint node, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type, byte[] buffer, ref uint size, uint flags);

    internal sealed record Endpoint(
        IntPtr Handle,
        uint Type,
        string Label,
        bool Daxi,
        ushort Page,
        ushort Usage,
        uint ParentNode = 0,
        bool MouseComposite = false);

    internal static bool IsDaxiName(string s)
    {
        string trimmed = s.Trim();
        return trimmed.StartsWith("Daxi MX1", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("Daxi MX Pro 1", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsDaxiHardwarePath(string path) =>
        path.Contains("VID_276D&PID_1902", StringComparison.OrdinalIgnoreCase)
        || path.Contains("VID&0232C2_PID&0012", StringComparison.OrdinalIgnoreCase)
        || path.Contains("VID_32C2&PID_0012", StringComparison.OrdinalIgnoreCase);

    internal static bool IsValidUsage(Endpoint e) =>
        e.Type is 0 or 1
        || (e.Type == 2 && (e.Page, e.Usage) is (0x0c, 1) or (1, 0x80) or (0xFFBB, 1) or (0xFFBC, 0x88));

    internal static bool IsSupported(Endpoint e) =>
        e.Daxi && (e.Type is 0 or 1 || (e.Type == 2 && (e.Page, e.Usage) is (0x0c, 1) or (1, 0x80) or (0xFFBB, 1) or (0xFFBC, 0x88)));

    internal static bool MatchesScope(Endpoint e, DeviceScope scope, bool hasDaxi)
    {
        if (!IsValidUsage(e))
            return false;

        return scope switch
        {
            DeviceScope.DaxiOnly => e.Daxi,
            DeviceScope.AllDevices => true,
            _ => hasDaxi ? (e.Daxi || e.MouseComposite) : (e.Type == 0 || e.MouseComposite)
        };
    }

    private static string Property(uint node, uint property)
    {
        byte[] b = new byte[2048];
        uint n = (uint)b.Length;
        return CM_Get_DevNode_Registry_PropertyW(node, property, out _, b, ref n, 0) == 0
            ? Encoding.Unicode.GetString(b, 0, (int)Math.Min(n, (uint)b.Length)).TrimEnd('\0')
            : "";
    }

    private static (string Label, bool Daxi, uint CompositeNode) Identify(string path)
    {
        bool knownVidPid = IsDaxiHardwarePath(path);
        string p = path;
        if (p.StartsWith(@"\\?\") || p.StartsWith(@"\??\"))
            p = p[4..];

        int suffix = p.LastIndexOf("#{", StringComparison.Ordinal);
        if (suffix >= 0)
            p = p[..suffix];

        p = p.Replace('#', '\\');
        if (CM_Locate_DevNodeW(out uint node, p, 0) != 0)
            return (knownVidPid ? "Daxi MX Pro 1" : "Unidentified HID", knownVidPid, 0);

        string label = "HID";
        uint compositeParent = 0;

        for (int depth = 0; depth < 16; depth++)
        {
            string name = Property(node, 0x0D);
            string desc = Property(node, 1);

            if (depth == 0)
                label = name.Length > 0 ? name : desc.Length > 0 ? desc : label;

            // Capture USB Composite Device (often depth 2 for multi-interface MI_00 / MI_01 dongles) or depth 1 parent.
            if (depth == 1 && compositeParent == 0)
                compositeParent = node;
            else if (depth == 2 && desc.Contains("Composite", StringComparison.OrdinalIgnoreCase))
                compositeParent = node;

            if (IsDaxiName(name) || IsDaxiName(desc))
                return (IsDaxiName(name) ? name : desc, true, compositeParent);

            if (CM_Get_Parent(out uint parent, node, 0) != 0 || parent == node)
                break;

            node = parent;
        }

        if (knownVidPid)
            return ("Daxi MX Pro 1 (2.4G)", true, compositeParent);

        return (label, false, compositeParent);
    }

    internal static List<Endpoint> Enumerate()
    {
        uint count = 0;
        uint size = (uint)Marshal.SizeOf<Device>();
        if (GetRawInputDeviceList(null, ref count, size) == uint.MaxValue || count == 0)
            return [];

        uint capacity = count + 8;
        var list = new Device[capacity];
        uint received = GetRawInputDeviceList(list, ref capacity, size);
        if (received == uint.MaxValue)
            return [];

        var raw = new List<Endpoint>();
        foreach (var d in list.Take((int)received))
        {
            uint chars = 0;
            if (GetRawInputDeviceInfo(d.Handle, NameCommand, null, ref chars) == uint.MaxValue || chars == 0)
                continue;

            var b = new StringBuilder((int)chars + 1);
            if (GetRawInputDeviceInfo(d.Handle, NameCommand, b, ref chars) == uint.MaxValue)
                continue;

            var id = Identify(b.ToString());
            ushort page = 0;
            ushort usage = 0;
            if (d.Type == 2)
            {
                uint infoSize = (uint)Marshal.SizeOf<DeviceInfo>();
                var info = new DeviceInfo { Size = infoSize };
                if (GetDeviceInfo(d.Handle, InfoCommand, ref info, ref infoSize) != uint.MaxValue)
                {
                    page = info.UsagePage;
                    usage = info.Usage;
                }
            }

            raw.Add(new Endpoint(d.Handle, d.Type, id.Label, id.Daxi, page, usage, id.CompositeNode));
        }

        var mouseParents = raw
            .Where(e => e.Type == 0 && e.ParentNode != 0)
            .Select(e => e.ParentNode)
            .ToHashSet();

        return raw
            .Select(e => e with { MouseComposite = e.Daxi || (e.ParentNode != 0 && mouseParents.Contains(e.ParentNode)) })
            .ToList();
    }

    internal static void Register(IntPtr hwnd, bool background, bool keyboard = true)
    {
        uint flags = 0x2000u | (background ? 0x100u : 0u);
        List<Registration> registrations =
        [
            new() { Page = 1, Usage = 2, Flags = flags, Target = hwnd },
            new() { Page = 1, Usage = 6, Flags = flags, Target = hwnd },
            new() { Page = 0x0c, Usage = 1, Flags = flags, Target = hwnd },
            new() { Page = 1, Usage = 0x80, Flags = flags, Target = hwnd },
            new() { Page = DaxiHardware.VendorUsagePage, Usage = DaxiHardware.VendorUsage, Flags = flags, Target = hwnd },
            new() { Page = 0xFFBC, Usage = 0x0088, Flags = flags, Target = hwnd }
        ];

        if (!keyboard)
            registrations.RemoveAll(r => r.Page == 1 && r.Usage == 6);

        // Register core standard pages first, then optional vendor pages if present so startup never fails on machines without vendor HID collections.
        Registration[] core = [.. registrations.Where(r => r.Page != 0xFFBB && r.Page != 0xFFBC)];
        if (!RegisterRawInputDevices(core, (uint)core.Length, (uint)Marshal.SizeOf<Registration>()))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        foreach (var vendorReg in registrations.Where(r => r.Page is 0xFFBB or 0xFFBC))
        {
            Registration[] single = [vendorReg];
            _ = RegisterRawInputDevices(single, 1, (uint)Marshal.SizeOf<Registration>());
        }
    }

    internal static void Unregister(bool keyboard)
    {
        var usages = new List<(ushort Page, ushort Usage)> { (1, 2), (0x0c, 1), (1, 0x80), (0xFFBB, 1), (0xFFBC, 0x88) };
        if (keyboard) usages.Add((1, 6));
        var registrations = usages.Select(u => new Registration { Page = u.Page, Usage = u.Usage, Flags = 1 }).ToArray();
        if (!RegisterRawInputDevices(registrations, (uint)registrations.Length, (uint)Marshal.SizeOf<Registration>()))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
    }

    internal static IEnumerable<string> Decode(
        IntPtr input,
        IReadOnlyDictionary<IntPtr, Endpoint> allowed,
        HashSet<string> down,
        DaxiHardware? hardware,
        out bool hardwareWokeUp,
        out bool fromVendorReport,
        bool includeMouseButtons = false,
        Action? onMouseActivity = null)
    {
        hardwareWokeUp = false;
        fromVendorReport = false;
        uint hs = (uint)Marshal.SizeOf<Header>();
        uint headerSize = hs;

        if (GetHeader(input, HeaderCommand, out Header header, ref headerSize, hs) == uint.MaxValue)
            return [];

        if (!allowed.TryGetValue(header.Device, out var endpoint))
        {
            // Never drop a newly awakened 0xFFBB vendor packet (e.g. Bluetooth LE mouse reconnecting with a new RawInput handle
            // milliseconds before the 500ms WM_DEVICECHANGE debounce refreshes _allowedEndpoints).
            if (header.Type == 2 && hardware != null)
            {
                uint infoSize = (uint)Marshal.SizeOf<DeviceInfo>();
                var info = new DeviceInfo { Size = infoSize };
                if (GetDeviceInfo(header.Device, InfoCommand, ref info, ref infoSize) != uint.MaxValue
                    && info.UsagePage == DaxiHardware.VendorUsagePage
                    && info.Usage == DaxiHardware.VendorUsage)
                {
                    uint chars = 0;
                    _ = GetRawInputDeviceInfo(header.Device, NameCommand, null, ref chars);
                    var name = new StringBuilder((int)Math.Min(chars + 1, 4096));
                    if (chars > 0 && chars < 4096
                        && GetRawInputDeviceInfo(header.Device, NameCommand, name, ref chars) != uint.MaxValue
                        && IsDaxiHardwarePath(name.ToString()))
                        endpoint = new Endpoint(header.Device, 2, "Daxi MX Pro 1 (0xFFBB)", true, info.UsagePage, info.Usage, 0, true);
                }
            }

            if (endpoint == null)
                return [];
        }

        // Ordinary movement is the hot path: inspect a fixed stack structure only,
        // after filtering the physical device, without allocating a native buffer.
        if (endpoint.Type == 0)
        {
            uint mouseSize = (uint)Marshal.SizeOf<MousePacket>();
            if (GetMousePacket(input, InputCommand, out var mouse, ref mouseSize, hs) == uint.MaxValue
                || mouse.Header.Device != header.Device || mouse.Extra == (uint)Actions.InjectedTag)
                return [];
            onMouseActivity?.Invoke();
            if (!includeMouseButtons || mouse.ButtonFlags == 0) return [];
            List<string> buttons = [];
            if ((mouse.ButtonFlags & 0x10) != 0) buttons.Add("Mouse:Middle");
            if ((mouse.ButtonFlags & 0x40) != 0) buttons.Add("Mouse:X1");
            if ((mouse.ButtonFlags & 0x100) != 0) buttons.Add("Mouse:X2");
            if ((mouse.ButtonFlags & 0x800) != 0 && mouse.ButtonData != 0)
                buttons.Add(mouse.ButtonData < 0 ? "Mouse:TiltLeft" : "Mouse:TiltRight");
            return buttons;
        }

        uint size = 0;
        if (GetRawInputData(input, InputCommand, IntPtr.Zero, ref size, hs) == uint.MaxValue || size < hs || size > 65536)
            return [];

        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(input, InputCommand, buf, ref size, hs) != size)
                return [];

            var h = Marshal.PtrToStructure<Header>(buf);
            if (h.Device != header.Device || h.Type != endpoint.Type)
                return [];

            IntPtr p = IntPtr.Add(buf, (int)hs);
            List<string> result = [];

            if (h.Type == 1 && size >= hs + 16)
            {
                int flags = (ushort)Marshal.ReadInt16(p, 2);
                int vk = (ushort)Marshal.ReadInt16(p, 6);
                uint extra = (uint)Marshal.ReadInt32(p, 12);
                if (vk == 0 || vk == 255 || extra == (uint)Actions.InjectedTag)
                    return [];

                if (vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5))
                    return [];

                string token = $"Key:{vk:X2}";
                string state = $"{h.Device}:{token}";
                if ((flags & 1) != 0)
                    down.Remove(state);
                else if (down.Add(state))
                    result.Add(token);
            }
            else if (includeMouseButtons && h.Type == 0 && size >= hs + 24)
            {
                int flags = (ushort)Marshal.ReadInt16(p, 4);
                foreach (var (bit, name) in new[] { (0x10, "Mouse:Middle"), (0x40, "Mouse:X1"), (0x100, "Mouse:X2") })
                {
                    if ((flags & bit) != 0)
                        result.Add(name);
                }
                if ((flags & 0x800) != 0)
                    result.Add(Marshal.ReadInt16(p, 6) < 0 ? "Mouse:TiltLeft" : "Mouse:TiltRight");
            }
            else if (h.Type == 2 && size >= hs + 8)
            {
                int length = Marshal.ReadInt32(p);
                int count = Marshal.ReadInt32(p, 4);
                if (length <= 0 || length > 64 || count <= 0 || ((long)length * count) > size - hs - 8)
                    return [];

                byte[] report = new byte[length];

                // Direct 0xFFBB hardware button / side-wheel protocol
                if (endpoint.Page == DaxiHardware.VendorUsagePage && endpoint.Usage == DaxiHardware.VendorUsage && hardware != null)
                {
                    fromVendorReport = true;
                    for (int i = 0; i < count; i++)
                    {
                        Marshal.Copy(IntPtr.Add(p, 8 + i * length), report, 0, length);
                        var hwTokens = hardware.DecodeReport(report, out bool woke, header.Device);
                        if (woke)
                            hardwareWokeUp = true;
                        result.AddRange(hwTokens);
                    }
                    return result;
                }

                string prefix = $"{h.Device}:Hid:";
                for (int i = 0; i < count; i++)
                {
                    Marshal.Copy(IntPtr.Add(p, 8 + i * length), report, 0, length);
                    string? token = HidToken(endpoint.Page, endpoint.Usage, report);
                    if (token == null)
                    {
                        down.RemoveWhere(s => s.StartsWith(prefix, StringComparison.Ordinal));
                        continue;
                    }

                    string state = $"{h.Device}:{token}";
                    if (down.Contains(state))
                        continue;

                    down.RemoveWhere(s => s.StartsWith(prefix, StringComparison.Ordinal));
                    down.Add(state);
                    result.Add(token);
                }
            }

            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    internal static string? HidToken(ushort page, ushort usage, byte[] report)
    {
        if ((page, usage) is not ((0x0c, 1) or (1, 0x80) or (0xFFBC, 0x88)) || report.Length < 2 || report.Skip(1).All(b => b == 0))
            return null;
        return $"Hid:{page:X4}:{usage:X4}:{Convert.ToHexString(report)}";
    }
}

#nullable enable
using System.Diagnostics;
using System.Runtime.InteropServices;
using GHelper.Peripherals.Mouse.Models.Daxi;

namespace GHelper.Input;

internal static class Actions
{
    // Magic tag attached to all synthesized inputs so our hooks never re-intercept them.
    internal const nuint InjectedTag = 0xDA81C0DE;

    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint KeyExtended = 0x0001;
    private const uint KeyUp = 0x0002;
    private const uint KeyUnicode = 0x0004;
    private const uint MouseWheel = 0x0800;
    private const uint MouseHWheel = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Key;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public UIntPtr Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    private static bool IsExtendedKey(ushort vk) =>
        vk is 0x5B or 0x5C or 0x5D
            or (>= 0x21 and <= 0x28)
            or 0x2C or 0x2D or 0x2E
            or 0x6F or 0x90
            or (>= 0xA6 and <= 0xB3);

    private static Input MakeKey(ushort key, bool up) => new()
    {
        Type = InputKeyboard,
        Data = new()
        {
            Keyboard = new()
            {
                Key = key,
                Flags = (up ? KeyUp : 0u) | (IsExtendedKey(key) ? KeyExtended : 0u),
                Extra = (UIntPtr)InjectedTag
            }
        }
    };

    private static Input MakeUnicodeChar(char ch, bool up) => new()
    {
        Type = InputKeyboard,
        Data = new()
        {
            Keyboard = new()
            {
                Key = 0,
                Scan = ch,
                Flags = KeyUnicode | (up ? KeyUp : 0u),
                Extra = (UIntPtr)InjectedTag
            }
        }
    };

    private static void Send(ushort[] keys)
    {
        var events = keys.Select(k => MakeKey(k, false))
            .Concat(keys.Reverse().Select(k => MakeKey(k, true)))
            .ToArray();

        int structSize = Marshal.SizeOf<Input>();
        uint n = SendInput((uint)events.Length, events, structSize);
        if (n != events.Length)
        {
            if (n > 0)
            {
                var release = keys.Take(Math.Min((int)n, keys.Length))
                    .Reverse()
                    .Select(k => MakeKey(k, true))
                    .ToArray();
                SendInput((uint)release.Length, release, structSize);
            }
            throw new InvalidOperationException("Windows blocked the input (foreground window may be running as Administrator).");
        }
    }

    private static void SendText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        List<Input> batch = new(Math.Min(128, text.Length * 2));
        int structSize = Marshal.SizeOf<Input>();

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                continue;

            if (ch is '\n' or '\r')
            {
                batch.Add(MakeKey(0x0D, false));
                batch.Add(MakeKey(0x0D, true));
            }
            else
            {
                batch.Add(MakeUnicodeChar(ch, false));
                batch.Add(MakeUnicodeChar(ch, true));
            }

            if (batch.Count >= 120)
            {
                var chunk = batch.ToArray();
                SendInput((uint)chunk.Length, chunk, structSize);
                batch.Clear();
            }
        }

        if (batch.Count > 0)
        {
            var chunk = batch.ToArray();
            uint n = SendInput((uint)chunk.Length, chunk, structSize);
            if (n == 0)
                throw new InvalidOperationException("Windows blocked typing into the active window.");
        }
    }

    private static Input MakeMouse(uint flags, uint data = 0) => new()
    {
        Type = InputMouse,
        Data = new()
        {
            Mouse = new()
            {
                MouseData = data,
                Flags = flags,
                Extra = (UIntPtr)InjectedTag
            }
        }
    };

    private static void Click(uint down, uint up, uint data = 0)
    {
        Input[] events = [MakeMouse(down, data), MakeMouse(up, data)];
        int structSize = Marshal.SizeOf<Input>();
        uint n = SendInput((uint)events.Length, events, structSize);
        if (n != events.Length)
        {
            if (n == 1)
                SendInput(1, [events[1]], structSize);
            throw new InvalidOperationException("Windows rejected the mouse click.");
        }
    }

    private static void DoubleClick()
    {
        Input[] events =
        [
            MakeMouse(0x0002), MakeMouse(0x0004),
            MakeMouse(0x0002), MakeMouse(0x0004)
        ];
        uint n = SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
        if (n == 0)
            throw new InvalidOperationException("Windows rejected the double click.");
    }

    private static void Scroll(bool vertical, int delta)
    {
        Input[] events = [MakeMouse(vertical ? MouseWheel : MouseHWheel, unchecked((uint)delta))];
        uint n = SendInput(1, events, Marshal.SizeOf<Input>());
        if (n != 1)
            throw new InvalidOperationException("Windows rejected the scroll action.");
    }

    /// <summary>
    /// Replays the native standard mouse input when a 0xFFBB hardware-redirected packet arrives
    /// right after the cursor moved onto a profile that does not replace that button.
    /// </summary>
    internal static bool RunNativeFallback(string canonicalTrigger)
    {
        switch (canonicalTrigger)
        {
            case "Mouse:Middle" or "Hw:0004":
                Click(0x0020, 0x0040);
                return true;
            case "Mouse:X1" or "Hw:0008":
                Click(0x0080, 0x0100, 1);
                return true;
            case "Mouse:X2" or "Hw:0010":
                Click(0x0080, 0x0100, 2);
                return true;
            case "Mouse:TiltRight" or "Hw:0100":
                Scroll(vertical: false, delta: 120);
                return true;
            case "Mouse:TiltLeft" or "Hw:0200":
                Scroll(vertical: false, delta: -120);
                return true;
            case "Hw:0400":
                Send([0x5B, 'D']);
                return true;
            default:
                return false;
        }
    }

    internal static void Run(Slot slot)
    {
        switch (slot.Action)
        {
            case "None":
            case "Disable button":
                return;

            case "Keyboard shortcut":
                Send(ShortcutParser.Parse(slot.Target));
                break;

            // Quick Editing
            case "Copy": Send([0x11, 'C']); break;
            case "Paste": Send([0x11, 'V']); break;
            case "Cut": Send([0x11, 'X']); break;
            case "Undo": Send([0x11, 'Z']); break;
            case "Redo": Send([0x11, 'Y']); break;
            case "Select all": Send([0x11, 'A']); break;

            // Mouse Clicks
            case "Left click": Click(0x0002, 0x0004); break;
            case "Double click": DoubleClick(); break;
            case "Right click": Click(0x0008, 0x0010); break;
            case "Middle click": Click(0x0020, 0x0040); break;
            case "Back click": Click(0x0080, 0x0100, 1); break;
            case "Forward click": Click(0x0080, 0x0100, 2); break;

            // Mouse Scroll
            case "Scroll up": Scroll(vertical: true, delta: 120); break;
            case "Scroll down": Scroll(vertical: true, delta: -120); break;
            case "Scroll right": Scroll(vertical: false, delta: 120); break;
            case "Scroll left": Scroll(vertical: false, delta: -120); break;

            // Media & Audio
            case "Volume up": Send([0xAF]); break;
            case "Volume down": Send([0xAE]); break;
            case "Mute": Send([0xAD]); break;
            case "Play / Pause": Send([0xB3]); break;
            case "Next track": Send([0xB0]); break;
            case "Previous track": Send([0xB1]); break;

            // System & Windows
            case "Task View": Send([0x5B, 0x09]); break;
            case "Next desktop": Send([0x5B, 0x11, 0x27]); break;
            case "Previous desktop": Send([0x5B, 0x11, 0x25]); break;
            case "Show desktop": Send([0x5B, 'D']); break;
            case "Close window": Send([0x12, 0x73]); break;
            case "Screenshot": Send([0x5B, 0x10, 'S']); break;

            // Custom Text & Launchers
            case "Type text":
                SendText(slot.Target);
                break;

            case "Launch file or app":
                if (!Path.IsPathFullyQualified(slot.Target) || (!File.Exists(slot.Target) && !Directory.Exists(slot.Target)))
                    throw new FileNotFoundException("Target file or folder was not found.");
                using (Process.Start(new ProcessStartInfo(slot.Target) { UseShellExecute = true })) { }
                break;

            case "Open URL":
                string normalizedUrl = Profile.NormalizeTarget("Open URL", slot.Target);
                if (!Uri.TryCreate(normalizedUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
                    throw new InvalidDataException("Invalid URL.");
                using (Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true })) { }
                break;
        }
    }
}

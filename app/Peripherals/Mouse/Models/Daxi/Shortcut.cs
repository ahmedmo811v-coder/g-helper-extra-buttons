#nullable enable
using System.Windows.Forms;

namespace GHelper.Peripherals.Mouse.Models.Daxi;

internal static class ShortcutParser
{
    private static readonly (string Name, ushort Vk, string[] Aliases)[] KeyTable =
    [
        ("Ctrl", 0x11, ["Control", "ControlKey", "LControlKey", "RControlKey"]),
        ("Alt", 0x12, ["Menu", "LMenu", "RMenu"]),
        ("Shift", 0x10, ["ShiftKey", "LShiftKey", "RShiftKey"]),
        ("Win", 0x5B, ["LWin", "RWin", "Windows"]),

        ("Tab", 0x09, []),
        ("Enter", 0x0D, ["Return"]),
        ("Escape", 0x1B, ["Esc"]),
        ("Space", 0x20, ["Spacebar"]),
        ("Backspace", 0x08, ["Back"]),
        ("Delete", 0x2E, ["Del"]),
        ("Insert", 0x2D, ["Ins"]),
        ("Home", 0x24, []),
        ("End", 0x23, []),
        ("PageUp", 0x21, ["PgUp", "Prior"]),
        ("PageDown", 0x22, ["PgDn", "Next"]),
        ("Left", 0x25, ["LeftArrow"]),
        ("Up", 0x26, ["UpArrow"]),
        ("Right", 0x27, ["RightArrow"]),
        ("Down", 0x28, ["DownArrow"]),

        ("PrintScreen", 0x2C, ["PrtSc", "Snapshot"]),
        ("Pause", 0x13, ["Break"]),
        ("CapsLock", 0x14, ["Capital"]),
        ("NumLock", 0x90, []),
        ("ScrollLock", 0x91, ["Scroll"]),
        ("MenuKey", 0x5D, ["Apps"]),

        ("Num0", 0x60, ["NumPad0"]),
        ("Num1", 0x61, ["NumPad1"]),
        ("Num2", 0x62, ["NumPad2"]),
        ("Num3", 0x63, ["NumPad3"]),
        ("Num4", 0x64, ["NumPad4"]),
        ("Num5", 0x65, ["NumPad5"]),
        ("Num6", 0x66, ["NumPad6"]),
        ("Num7", 0x67, ["NumPad7"]),
        ("Num8", 0x68, ["NumPad8"]),
        ("Num9", 0x69, ["NumPad9"]),
        ("NumMultiply", 0x6A, ["Multiply"]),
        ("NumAdd", 0x6B, ["Add"]),
        ("NumSubtract", 0x6D, ["Subtract"]),
        ("NumDecimal", 0x6E, ["Decimal"]),
        ("NumDivide", 0x6F, ["Divide"]),

        ("Semicolon", 0xBA, [";", "OemSemicolon", "Oem1"]),
        ("Equals", 0xBB, ["=", "Oemplus"]),
        ("Comma", 0xBC, [",", "Oemcomma"]),
        ("Minus", 0xBD, ["-", "OemMinus"]),
        ("Period", 0xBE, [".", "OemPeriod"]),
        ("Slash", 0xBF, ["/", "OemQuestion", "Oem2"]),
        ("Backquote", 0xC0, ["`", "~", "Tilde", "Oemtilde", "Oem3"]),
        ("OpenBracket", 0xDB, ["[", "OemOpenBrackets", "Oem4"]),
        ("Backslash", 0xDC, ["\\", "OemPipe", "Oem5"]),
        ("CloseBracket", 0xDD, ["]", "OemCloseBrackets", "Oem6"]),
        ("Quote", 0xDE, ["'", "OemQuotes", "Oem7"]),

        ("VolumeMute", 0xAD, ["Mute"]),
        ("VolumeDown", 0xAE, []),
        ("VolumeUp", 0xAF, []),
        ("MediaNext", 0xB0, ["MediaNextTrack"]),
        ("MediaPrev", 0xB1, ["MediaPreviousTrack"]),
        ("MediaStop", 0xB2, []),
        ("MediaPlayPause", 0xB3, ["PlayPause"]),
        ("BrowserBack", 0xA6, []),
        ("BrowserForward", 0xA7, []),
        ("BrowserRefresh", 0xA8, []),
        ("BrowserHome", 0xAC, [])
    ];

    private static readonly Dictionary<string, ushort> NameToVk = BuildNameMap();
    private static readonly Dictionary<ushort, string> VkToName = BuildVkMap();

    private static Dictionary<string, ushort> BuildNameMap()
    {
        var map = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in KeyTable)
        {
            map[entry.Name] = entry.Vk;
            foreach (string alias in entry.Aliases)
                map[alias] = entry.Vk;
        }
        return map;
    }

    private static Dictionary<ushort, string> BuildVkMap()
    {
        var map = new Dictionary<ushort, string>();
        foreach (var entry in KeyTable)
            map.TryAdd(entry.Vk, entry.Name);
        return map;
    }

    internal static bool IsModifier(ushort vk) =>
        vk is 0x11 or 0x12 or 0x10 or 0x5B;

    internal static ushort[] Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidDataException("Press or enter a shortcut such as Ctrl+C or F5.");

        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 1 or > 5)
            throw new InvalidDataException("Use a key or shortcut such as Ctrl+Shift+T or F5.");

        List<ushort> result = [];
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i];
            ushort key = ParseSingleKey(p);
            bool modifier = IsModifier(key);
            if ((parts.Length > 1 && modifier != (i < parts.Length - 1)) || result.Contains(key))
                throw new InvalidDataException("Press modifiers (Ctrl/Alt/Shift/Win) together with one main key.");
            result.Add(key);
        }
        return [.. result];
    }

    private static ushort ParseSingleKey(string token)
    {
        if (NameToVk.TryGetValue(token, out ushort known))
            return known;

        if (token.Length == 1 && (char.IsAsciiLetter(token[0]) || char.IsAsciiDigit(token[0])))
            return char.ToUpperInvariant(token[0]);

        if (token.Length == 2 && (token[0] is 'D' or 'd') && char.IsAsciiDigit(token[1]))
            return token[1];

        if ((token[0] is 'F' or 'f') && int.TryParse(token.AsSpan(1), out int f) && f is >= 1 and <= 24)
            return (ushort)(0x70 + f - 1);

        throw new InvalidDataException("Unsupported key: " + token);
    }

    internal static string Format(ReadOnlySpan<ushort> vks)
    {
        List<string> parts = [];
        foreach (ushort vk in vks)
            parts.Add(FormatVk(vk));
        return string.Join("+", parts);
    }

    internal static string FormatVk(ushort vk)
    {
        if (VkToName.TryGetValue(vk, out string? name))
            return name;
        if (vk is >= 'A' and <= 'Z' or >= '0' and <= '9')
            return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87)
            return "F" + (vk - 0x70 + 1);
        return ((Keys)vk).ToString();
    }

    internal static bool TryNormalizeModifierKey(Keys code, out string formatted)
    {
        formatted = code switch
        {
            Keys.ControlKey or Keys.LControlKey or Keys.RControlKey => "Ctrl",
            Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey => "Shift",
            Keys.Menu or Keys.LMenu or Keys.RMenu => "Alt",
            Keys.LWin or Keys.RWin => "Win",
            _ => ""
        };
        return formatted.Length > 0;
    }

    internal static bool TryRecordKeyEvent(KeyEventArgs e, bool winDown, out string formatted)
    {
        formatted = "";
        Keys code = e.KeyCode;

        // Ignore standalone modifier presses while waiting for the main key
        if (code is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey
            or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey
            or Keys.Menu or Keys.LMenu or Keys.RMenu
            or Keys.LWin or Keys.RWin or Keys.None)
        {
            return false;
        }

        ushort mainVk = (ushort)((int)code & 0xFF);
        if (mainVk == 0x5C) // RWin normalized
            return false;

        List<ushort> keys = [];
        if (e.Control) keys.Add(0x11);
        if (e.Alt) keys.Add(0x12);
        if (e.Shift) keys.Add(0x10);
        if (winDown) keys.Add(0x5B);
        keys.Add(mainVk);

        try
        {
            formatted = Format(keys.ToArray());
            _ = Parse(formatted);
            return true;
        }
        catch
        {
            return false;
        }
    }
}

#nullable enable
using System.Text.Json;

namespace GHelper.Peripherals.Mouse.Models.Daxi;

public sealed record Slot(
    string Label,
    string Original = "",
    string Trigger = "",
    string Action = "None",
    string Target = "",
    bool Replace = true,
    bool Enabled = true);

public static class Profile
{
    public static readonly string[] Actions =
    [
        "None",
        "Keyboard shortcut",
        "Copy",
        "Paste",
        "Cut",
        "Undo",
        "Redo",
        "Select all",
        "Left click",
        "Double click",
        "Right click",
        "Middle click",
        "Back click",
        "Forward click",
        "Scroll up",
        "Scroll down",
        "Scroll left",
        "Scroll right",
        "Volume up",
        "Volume down",
        "Mute",
        "Play / Pause",
        "Next track",
        "Previous track",
        "Task View",
        "Next desktop",
        "Previous desktop",
        "Show desktop",
        "Close window",
        "Screenshot",
        "Type text",
        "Launch file or app",
        "Open URL",
        "Disable button"
    ];

    public static List<Slot> Defaults() =>
    [
        new("Button 1", "Middle click"),
        new("Button 2", "Back"),
        new("Button 3", "R"),
        new("Tilt left", "Q"),
        new("Tilt right", "E"),
        new("Side up", "P"),
        new("Side down", "O"),
        new("Button 4", "G")
    ];

    public static string PathName => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DaxiControl",
        "profile.json");

    public static bool NeedsTarget(string? action) =>
        action is "Keyboard shortcut" or "Type text" or "Launch file or app" or "Open URL";

    public static bool IsTypingKeyTrigger(string? trigger)
    {
        if (string.IsNullOrEmpty(trigger) || !trigger.StartsWith("Key:", StringComparison.Ordinal))
            return false;

        if (!int.TryParse(trigger.AsSpan(4), System.Globalization.NumberStyles.HexNumber, null, out int vk))
            return false;

        // Letters, digits, space, enter, tab, backspace, and standard OEM typing keys
        return vk is (>= 0x30 and <= 0x5A)
            or 0x08 or 0x09 or 0x0D or 0x20
            or (>= 0x60 and <= 0x6F)
            or (>= 0xBA and <= 0xDF);
    }

    public static bool DefaultReplaceFor(string? trigger) =>
        !IsTypingKeyTrigger(trigger);

    public static string NormalizeTarget(string? action, string? rawTarget)
    {
        if (!NeedsTarget(action))
            return "";

        if (action == "Type text")
            return rawTarget ?? "";

        string trimmed = (rawTarget ?? "").Trim();
        if (trimmed.Length == 0)
            return "";

        if (action == "Open URL" && !trimmed.Contains("://", StringComparison.Ordinal))
            return "https://" + trimmed;

        if (action == "Keyboard shortcut")
            return ShortcutParser.Format(ShortcutParser.Parse(trimmed));

        return trimmed;
    }

    public static List<Slot> Load(string path)
    {
        if (!File.Exists(path))
            return Defaults();

        var list = JsonSerializer.Deserialize<List<Slot>>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Empty profile.");

        if (list.Count != Defaults().Count || !list.Select(s => s.Label).SequenceEqual(Defaults().Select(s => s.Label)))
            throw new InvalidDataException("Unexpected profile layout.");

        Validate(list);
        return list;
    }

    public static void Validate(IEnumerable<Slot> slots)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in slots)
        {
            if (s is null || s.Label is null || s.Original is null || s.Trigger is null || s.Action is null || s.Target is null)
                throw new InvalidDataException("Invalid profile field.");

            if (s.Trigger is "Mouse:Left" or "Mouse:Right")
                throw new InvalidDataException("Primary left/right mouse buttons cannot be used as triggers.");

            if (s.Trigger.Length != 0 && !seen.Add(s.Trigger))
                throw new InvalidDataException("A button is assigned more than once: " + s.Trigger);

            if (!Actions.Contains(s.Action))
                throw new InvalidDataException("Unsupported action: " + s.Action);

            if (s.Action == "Keyboard shortcut")
                _ = ShortcutParser.Parse(s.Target);

            if (s.Action == "Open URL")
            {
                string candidate = NormalizeTarget(s.Action, s.Target);
                if (!Uri.TryCreate(candidate, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(u.Host))
                    throw new InvalidDataException("Enter a valid website URL for " + s.Label);
            }

            if (s.Action == "Launch file or app" && !Path.IsPathFullyQualified(s.Target))
                throw new InvalidDataException("Choose a full file or folder path for " + s.Label);

            if (s.Action == "Type text" && s.Target.Length == 0)
                throw new InvalidDataException("Enter the text to type for " + s.Label);
        }
    }

    public static void Save(string path, List<Slot> slots)
    {
        Validate(slots);
        SaveJsonAtomic(path, slots);
    }

    internal static void SaveJsonAtomic<T>(string path, T data)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }
}

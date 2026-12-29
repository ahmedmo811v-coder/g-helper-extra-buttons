#nullable enable
using System.Text.Json;

namespace GHelper.Peripherals.Mouse.Models.Daxi;

internal enum DeviceScope
{
    Auto = 0,
    DaxiOnly = 1,
    AllDevices = 2
}

internal sealed record AppSettings(
    bool Active = true,
    DeviceScope Scope = DeviceScope.Auto,
    bool MinimizeToTray = true);

internal static class Bindings
{
    internal static string NormalizeTrigger(string trigger) => trigger switch
    {
        "Hw:0004" => "Mouse:Middle", "Hw:0008" => "Mouse:X1", "Hw:0010" => "Mouse:X2",
        "Mouse:TiltRight" => "Hw:0100", "Mouse:TiltLeft" => "Hw:0200", _ => trigger
    };
    internal static string PathName => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DaxiControl",
        "bindings.json");

    internal static string SettingsPathName => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DaxiControl",
        "settings.json");

    internal static List<Slot> Load(string path, string? legacyPath)
    {
        if (File.Exists(path))
        {
            var rows = JsonSerializer.Deserialize<List<Slot>>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Empty assignments.");
            Validate(rows);
            return rows;
        }

        if (legacyPath != null && File.Exists(legacyPath))
        {
            var rows = Profile.Load(legacyPath)
                .Where(s => s.Trigger.Length > 0 && s.Action != "None")
                .Select(s => s with { Replace = Profile.DefaultReplaceFor(s.Trigger), Enabled = true })
                .ToList();
            Validate(rows);
            return rows;
        }

        return [];
    }

    internal static void Validate(IEnumerable<Slot> rows)
    {
        var list = rows.ToList();
        Profile.Validate(list);
        foreach (var s in list)
        {
            if (string.IsNullOrWhiteSpace(s.Trigger) || s.Action == "None")
                throw new InvalidDataException("An assignment needs a mouse button and an action.");
        }
    }

    internal static List<Slot> Upsert(IEnumerable<Slot> rows, Slot binding)
    {
        var normalized = binding with
        {
            Target = Profile.NormalizeTarget(binding.Action, binding.Target)
        };

        var list = rows.ToList();
        int index = list.FindIndex(s => s.Trigger == normalized.Trigger);
        if (index < 0)
            list.Add(normalized);
        else
            list[index] = normalized;

        Validate(list);
        return list;
    }

    internal static void Save(string path, List<Slot> rows)
    {
        Validate(rows);
        Profile.Save(path, rows);
    }

    internal static AppSettings LoadSettings(string? customPath = null)
    {
        string path = customPath ?? SettingsPathName;
        if (!File.Exists(path))
            return new AppSettings();

        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    internal static void SaveSettings(AppSettings settings, string? customPath = null)
    {
        string path = customPath ?? SettingsPathName;
        Profile.SaveJsonAtomic(path, settings);
    }
}

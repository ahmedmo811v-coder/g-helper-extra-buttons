#nullable enable
using System.Text.Json;

namespace GHelper.Peripherals.Mouse.Models.Daxi;

internal sealed record ImportedDaxiSettings(ProfileDocument Document, bool? Active);

internal static class DaxiSettings
{
    // The destination's existence is the migration marker. Validate everything before
    // committing it, so damaged source files remain available for recovery.
    internal static ImportedDaxiSettings LoadOrImport(string destination, string legacyDirectory)
    {
        if (File.Exists(destination))
        {
            var existing = JsonSerializer.Deserialize<ProfileDocument>(File.ReadAllText(destination))
                ?? throw new InvalidDataException("Daxi profiles file is empty.");
            return new(ProfileStore.ValidateAndNormalize(existing), null);
        }

        var sourceProfiles = Path.Combine(legacyDirectory, "profiles.json");
        ProfileDocument document;
        if (File.Exists(sourceProfiles))
        {
            document = JsonSerializer.Deserialize<ProfileDocument>(File.ReadAllText(sourceProfiles))
                ?? throw new InvalidDataException("Original Daxi profiles file is empty.");
            document = ProfileStore.ValidateAndNormalize(document);
        }
        else
        {
            document = ProfileStore.CreateDefaultDocument(Bindings.Load(
                Path.Combine(legacyDirectory, "bindings.json"), Path.Combine(legacyDirectory, "profile.json")));
        }

        bool? active = null;
        var settingsPath = Path.Combine(legacyDirectory, "settings.json");
        if (File.Exists(settingsPath))
        {
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(settingsPath))
                ?? throw new InvalidDataException("Original Daxi settings file is empty.");
            active = settings.Active;
        }

        ProfileStore.Save(destination, document);
        return new(document, active);
    }
}

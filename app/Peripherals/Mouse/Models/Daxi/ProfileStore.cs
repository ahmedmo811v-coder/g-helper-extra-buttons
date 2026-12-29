#nullable enable
using System.Text.Json;

namespace GHelper.Peripherals.Mouse.Models.Daxi;

public sealed record UserProfile(
    string Id,
    string Name,
    bool IsDefault,
    List<Slot> Bindings,
    List<string> LinkedApps,
    int? PointerSpeed = null);

public sealed record ProfileDocument(
    int Version,
    List<UserProfile> Profiles);

public sealed record AppLinkConflict(
    string ExePath,
    string ExistingProfileId,
    string ExistingProfileName);

public sealed record ResolvedProfile(
    UserProfile Profile,
    string? MatchedExePath)
{
    public string? MatchedExeName =>
        string.IsNullOrEmpty(MatchedExePath) ? null : Path.GetFileName(MatchedExePath);
}

internal static class ProfileStore
{
    internal const string DefaultId = "default";
    internal const string DefaultName = "Default";
    internal const int CurrentVersion = 1;
    internal const int MinPointerSpeed = 1;
    internal const int MaxPointerSpeed = 20;

    internal static string PathName => Path.Combine(AppConfig.ConfigDirectory, "daxi-profiles.json");

    internal static ProfileDocument CreateDefaultDocument(List<Slot>? initialDefaultBindings = null) =>
        new(
            Version: CurrentVersion,
            Profiles:
            [
                new UserProfile(
                    Id: DefaultId,
                    Name: DefaultName,
                    IsDefault: true,
                    Bindings: initialDefaultBindings != null ? [.. initialDefaultBindings] : [],
                    LinkedApps: [])
            ]);

    internal static string NormalizeExePath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            throw new InvalidDataException("Choose a valid application (.exe) path.");

        string trimmed = rawPath.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(trimmed))
            throw new InvalidDataException("Application path must be a full path: " + trimmed);

        string full = Path.GetFullPath(trimmed);
        if (!full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Linked application must be an executable (.exe) file.");

        return full;
    }

    internal static ProfileDocument LoadOrMigrate(
        string profilesPath,
        string? legacyBindingsPath,
        string? legacyProfilePath)
    {
        if (File.Exists(profilesPath))
        {
            var doc = JsonSerializer.Deserialize<ProfileDocument>(File.ReadAllText(profilesPath))
                ?? throw new InvalidDataException("Profiles file is empty.");

            var normalized = ValidateAndNormalize(doc);
            return normalized;
        }

        // First run after upgrade: migrate existing bindings.json (or legacy profile.json) into Default profile without losing anything.
        List<Slot> migratedSlots = [];
        if ((legacyBindingsPath != null && File.Exists(legacyBindingsPath))
            || (legacyProfilePath != null && File.Exists(legacyProfilePath)))
        {
            string bindingsCandidate = legacyBindingsPath ?? Path.Combine(Path.GetDirectoryName(profilesPath) ?? "", "bindings.json");
            migratedSlots = Bindings.Load(bindingsCandidate, legacyProfilePath);
        }

        var migratedDoc = CreateDefaultDocument(migratedSlots);
        Save(profilesPath, migratedDoc);
        return migratedDoc;
    }

    internal static ProfileDocument ValidateAndNormalize(ProfileDocument doc)
    {
        if (doc is null || doc.Profiles is null || doc.Profiles.Count == 0)
            throw new InvalidDataException("Profiles list cannot be empty.");

        int defaultCount = doc.Profiles.Count(p => p is not null && (p.IsDefault || string.Equals(p.Id, DefaultId, StringComparison.OrdinalIgnoreCase)));
        if (defaultCount != 1)
            throw new InvalidDataException("Exactly one permanent Default profile is required.");

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenApps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var normalizedProfiles = new List<UserProfile>(doc.Profiles.Count);

        foreach (var p in doc.Profiles)
        {
            if (p is null || string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name))
                throw new InvalidDataException("Profile ID and Name are required.");

            bool isDef = p.IsDefault || string.Equals(p.Id, DefaultId, StringComparison.OrdinalIgnoreCase);
            string id = isDef ? DefaultId : p.Id.Trim();
            string name = isDef ? DefaultName : p.Name.Trim();

            if (!isDef && string.Equals(name, DefaultName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("'Default' is reserved for the permanent fallback profile.");

            if (!seenIds.Add(id))
                throw new InvalidDataException("Duplicate profile ID: " + id);

            if (!seenNames.Add(name))
                throw new InvalidDataException("A profile named '" + name + "' already exists.");

            var slots = (p.Bindings ?? [])
                .Select(s => s with { Trigger = Bindings.NormalizeTrigger(s.Trigger), Target = Profile.NormalizeTarget(s.Action, s.Target) })
                .ToList();
            Bindings.Validate(slots);
            ValidatePointerSpeed(p.PointerSpeed);

            var apps = new List<string>();
            if (!isDef && p.LinkedApps != null)
            {
                foreach (string rawApp in p.LinkedApps)
                {
                    string normApp = NormalizeExePath(rawApp);
                    if (seenApps.TryGetValue(normApp, out string? ownerName))
                    {
                        if (!string.Equals(ownerName, name, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException($"Application '{normApp}' is linked to both '{ownerName}' and '{name}'.");
                        continue;
                    }
                    seenApps[normApp] = name;
                    apps.Add(normApp);
                }
            }
            else if (isDef && p.LinkedApps is { Count: > 0 })
            {
                throw new InvalidDataException("Default profile is the fallback profile and cannot own exclusive app rules.");
            }

            normalizedProfiles.Add(new UserProfile(id, name, isDef, slots, apps, p.PointerSpeed));
        }

        // Keep Default first in order for predictable UI presentation
        var ordered = normalizedProfiles
            .OrderByDescending(p => p.IsDefault)
            .ToList();

        return new ProfileDocument(CurrentVersion, ordered);
    }

    internal static void Save(string path, ProfileDocument doc)
    {
        var validated = ValidateAndNormalize(doc);
        Profile.SaveJsonAtomic(path, validated);
    }

    internal static UserProfile GetDefault(ProfileDocument doc) =>
        doc.Profiles.First(p => p.IsDefault);

    internal static UserProfile GetByIdOrDefault(ProfileDocument doc, string? profileId) =>
        doc.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase))
        ?? GetDefault(doc);

    internal static (ProfileDocument Document, UserProfile Created) CreateProfile(
        ProfileDocument doc,
        string name,
        string? copyFromProfileId)
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0)
            throw new InvalidDataException("Enter a profile name.");
        if (string.Equals(trimmed, DefaultName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("'Default' is reserved. Choose a different profile name.");
        if (doc.Profiles.Any(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException($"A profile named '{trimmed}' already exists.");

        List<Slot> copiedSlots = [];
        int? copiedPointerSpeed = null;
        if (!string.IsNullOrWhiteSpace(copyFromProfileId))
        {
            var source = doc.Profiles.FirstOrDefault(p => string.Equals(p.Id, copyFromProfileId, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException("Source profile to copy was not found.");
            copiedSlots = source.Bindings.Select(s => s with { }).ToList();
            copiedPointerSpeed = source.PointerSpeed;
        }

        var created = new UserProfile(
            Id: Guid.NewGuid().ToString("N")[..12],
            Name: trimmed,
            IsDefault: false,
            Bindings: copiedSlots,
            LinkedApps: [],
            PointerSpeed: copiedPointerSpeed);

        var next = new ProfileDocument(CurrentVersion, [.. doc.Profiles, created]);
        return (ValidateAndNormalize(next), created);
    }

    internal static ProfileDocument RenameProfile(ProfileDocument doc, string profileId, string newName)
    {
        var target = doc.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Profile not found.");

        if (target.IsDefault)
            throw new InvalidDataException("The permanent Default profile cannot be renamed.");

        string trimmed = (newName ?? "").Trim();
        if (trimmed.Length == 0)
            throw new InvalidDataException("Enter a profile name.");
        if (string.Equals(trimmed, DefaultName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("'Default' is reserved. Choose a different profile name.");
        if (doc.Profiles.Any(p => !string.Equals(p.Id, target.Id, StringComparison.OrdinalIgnoreCase)
            && string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException($"A profile named '{trimmed}' already exists.");
        }

        var updated = doc.Profiles
            .Select(p => string.Equals(p.Id, target.Id, StringComparison.OrdinalIgnoreCase) ? p with { Name = trimmed } : p)
            .ToList();

        return ValidateAndNormalize(new ProfileDocument(CurrentVersion, updated));
    }

    internal static ProfileDocument DeleteProfile(ProfileDocument doc, string profileId)
    {
        var target = doc.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Profile not found.");

        if (target.IsDefault)
            throw new InvalidDataException("The permanent Default profile cannot be deleted.");

        var remaining = doc.Profiles
            .Where(p => !string.Equals(p.Id, target.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return ValidateAndNormalize(new ProfileDocument(CurrentVersion, remaining));
    }

    internal static ProfileDocument UpdateBindings(ProfileDocument doc, string profileId, List<Slot> nextBindings)
    {
        var target = doc.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Profile not found.");

        Bindings.Validate(nextBindings);

        var updated = doc.Profiles
            .Select(p => string.Equals(p.Id, target.Id, StringComparison.OrdinalIgnoreCase)
                ? p with { Bindings = [.. nextBindings] }
                : p)
            .ToList();

        return ValidateAndNormalize(new ProfileDocument(CurrentVersion, updated));
    }

    internal static void ValidatePointerSpeed(int? speed)
    {
        if (speed is < MinPointerSpeed or > MaxPointerSpeed)
            throw new InvalidDataException("Pointer speed must be between 1 and 20, or use the Windows speed.");
    }

    internal static ProfileDocument UpdatePointerSpeed(ProfileDocument doc, string profileId, int? speed)
    {
        ValidatePointerSpeed(speed);
        if (!doc.Profiles.Any(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Profile not found.");

        return ValidateAndNormalize(doc with
        {
            Profiles = doc.Profiles.Select(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase)
                ? p with { PointerSpeed = speed } : p).ToList()
        });
    }

    internal static AppLinkConflict? CheckAppConflict(ProfileDocument doc, string targetProfileId, string rawExePath)
    {
        string normPath = NormalizeExePath(rawExePath);
        foreach (var p in doc.Profiles)
        {
            if (string.Equals(p.Id, targetProfileId, StringComparison.OrdinalIgnoreCase))
                continue;

            if (p.LinkedApps.Any(a => string.Equals(a, normPath, StringComparison.OrdinalIgnoreCase)))
                return new AppLinkConflict(normPath, p.Id, p.Name);
        }
        return null;
    }

    internal static ProfileDocument LinkApp(
        ProfileDocument doc,
        string targetProfileId,
        string rawExePath,
        bool moveIfLinkedElsewhere)
    {
        var target = doc.Profiles.FirstOrDefault(p => string.Equals(p.Id, targetProfileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Profile not found.");

        if (target.IsDefault)
            throw new InvalidDataException("Default is active automatically for unlinked apps; create or select a custom profile to link applications.");

        string normPath = NormalizeExePath(rawExePath);
        var conflict = CheckAppConflict(doc, target.Id, normPath);
        if (conflict != null && !moveIfLinkedElsewhere)
            throw new InvalidDataException($"'{Path.GetFileName(normPath)}' is already linked to profile '{conflict.ExistingProfileName}'.");

        var updated = new List<UserProfile>(doc.Profiles.Count);
        foreach (var p in doc.Profiles)
        {
            if (string.Equals(p.Id, target.Id, StringComparison.OrdinalIgnoreCase))
            {
                var nextApps = p.LinkedApps.ToList();
                if (!nextApps.Any(a => string.Equals(a, normPath, StringComparison.OrdinalIgnoreCase)))
                    nextApps.Add(normPath);
                updated.Add(p with { LinkedApps = nextApps });
            }
            else if (conflict != null && string.Equals(p.Id, conflict.ExistingProfileId, StringComparison.OrdinalIgnoreCase))
            {
                var nextApps = p.LinkedApps
                    .Where(a => !string.Equals(a, normPath, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                updated.Add(p with { LinkedApps = nextApps });
            }
            else
            {
                updated.Add(p);
            }
        }

        return ValidateAndNormalize(new ProfileDocument(CurrentVersion, updated));
    }

    internal static ProfileDocument UnlinkApp(ProfileDocument doc, string profileId, string rawExePath)
    {
        var target = doc.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Profile not found.");

        string normPath = NormalizeExePath(rawExePath);
        var updated = doc.Profiles
            .Select(p => string.Equals(p.Id, target.Id, StringComparison.OrdinalIgnoreCase)
                ? p with
                {
                    LinkedApps = p.LinkedApps
                        .Where(a => !string.Equals(a, normPath, StringComparison.OrdinalIgnoreCase))
                        .ToList()
                }
                : p)
            .ToList();

        return ValidateAndNormalize(new ProfileDocument(CurrentVersion, updated));
    }

    internal static ResolvedProfile ResolveForExecutable(ProfileDocument doc, string? rawExePath)
    {
        var fallback = GetDefault(doc);
        if (string.IsNullOrWhiteSpace(rawExePath))
            return new ResolvedProfile(fallback, null);

        string normalized;
        try
        {
            normalized = Path.GetFullPath(rawExePath.Trim());
        }
        catch
        {
            return new ResolvedProfile(fallback, null);
        }

        foreach (var p in doc.Profiles)
        {
            if (p.IsDefault)
                continue;

            string? match = p.LinkedApps.FirstOrDefault(a => string.Equals(a, normalized, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                return new ResolvedProfile(p, match);
        }

        return new ResolvedProfile(fallback, null);
    }

    internal static string SuggestCopyName(ProfileDocument doc, string baseName)
    {
        string prefix = string.IsNullOrWhiteSpace(baseName) ? "Profile" : baseName.Trim();
        string candidate = prefix + " Copy";
        int n = 2;
        while (doc.Profiles.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{prefix} Copy {n}";
            n++;
        }
        return candidate;
    }
}

using System.Globalization;
using System.IO;
using UltimateUpdater.Resources;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The user's cleanup profiles, kept in settings.json. The two built-in profiles (<see cref="CleanupProfileIds"/>)
/// are rules and appear here only as read-only entries of <see cref="All"/>; everything else is stored. Every
/// change is written through <see cref="SettingsService.Save"/> and logged as one line.
/// </summary>
public sealed class CleanupProfileStore(SettingsService settings, LoggingService logging)
{
    /// <summary>The longest profile name kept; a longer one is cut.</summary>
    public const int MaxNameLength = 40;

    private static readonly object _lock = new();

    private List<CleanupProfile> Stored => settings.Current.CleanupProfiles;

    /// <summary>The two built-in profiles (named in the current language) first, then the user's profiles by name.</summary>
    public IReadOnlyList<CleanupProfile> All()
    {
        var result = new List<CleanupProfile>
        {
            new() { Id = CleanupProfileIds.Standard, Name = Strings.Get("CleanupProfileStandard") },
            new() { Id = CleanupProfileIds.Thorough, Name = Strings.Get("CleanupProfileThorough") },
        };

        lock (_lock)
            result.AddRange(Stored.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase));

        return result;
    }

    /// <summary>Matches an id first, then a name ignoring case, so a command line can say <c>thorough</c> or the
    /// localised word. Null when nothing matches.</summary>
    public CleanupProfile? Find(string? idOrName)
    {
        if (string.IsNullOrWhiteSpace(idOrName))
            return null;

        var key = idOrName.Trim();
        var all = All();
        return all.FirstOrDefault(p => string.Equals(p.Id, key, StringComparison.Ordinal))
            ?? all.FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>Stores the given ticks under a name. A name that already belongs to a user profile overwrites that
    /// profile (its id stays, so anything pointing at it keeps working). A built-in name, or an empty one, is
    /// refused with <see cref="ArgumentException"/>.</summary>
    public CleanupProfile Save(string name, IReadOnlyDictionary<string, bool> selection)
    {
        ArgumentNullException.ThrowIfNull(selection);

        var clean = (name ?? string.Empty).Trim();
        if (clean.Length > MaxNameLength)
            clean = clean[..MaxNameLength].TrimEnd();
        if (clean.Length == 0)
            throw new ArgumentException("A profile needs a name.", nameof(name));
        if (IsBuiltInName(clean))
            throw new ArgumentException("That name belongs to a built-in profile.", nameof(name));

        CleanupProfile profile;
        var overwritten = false;
        lock (_lock)
        {
            var existing = Stored.FirstOrDefault(p => string.Equals(p.Name, clean, StringComparison.CurrentCultureIgnoreCase));
            if (existing is null)
            {
                profile = new CleanupProfile
                {
                    Id = CleanupProfileIds.NewUserId(),
                    Name = clean,
                    CreatedAt = DateTimeOffset.UtcNow,
                };
                Stored.Add(profile);
            }
            else
            {
                profile = existing;
                overwritten = true;
            }

            profile.Selection = new Dictionary<string, bool>(selection, StringComparer.Ordinal);
        }

        Persist();
        logging.Info($"Cleanup profile \"{clean}\" {(overwritten ? "overwritten" : "saved")} ({profile.Selection.Count(e => e.Value)} of {profile.Selection.Count} areas ticked).");
        return profile;
    }

    /// <summary>Removes a user profile. A built-in id, or an id that is not stored, returns false. Deleting the
    /// last-used profile sends the last-used id back to Standard.</summary>
    public bool Delete(string id)
    {
        if (CleanupProfileIds.IsBuiltIn(id))
            return false;

        string name;
        lock (_lock)
        {
            var existing = Stored.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));
            if (existing is null)
                return false;

            name = existing.Name;
            Stored.Remove(existing);
            if (string.Equals(settings.Current.CleanupLastProfileId, id, StringComparison.Ordinal))
                settings.Current.CleanupLastProfileId = CleanupProfileIds.Standard;
        }

        Persist();
        logging.Info($"Cleanup profile \"{name}\" deleted.");
        return true;
    }

    /// <summary>The profile used last. Always an id that exists: Standard when the stored one is gone.</summary>
    public string LastUsedId
    {
        get
        {
            var id = settings.Current.CleanupLastProfileId;
            if (CleanupProfileIds.IsBuiltIn(id))
                return id;

            lock (_lock)
                return Stored.Any(p => string.Equals(p.Id, id, StringComparison.Ordinal)) ? id : CleanupProfileIds.Standard;
        }
    }

    /// <summary>Remembers a profile as the last used one. An id that names no profile is ignored.</summary>
    public void MarkUsed(string id)
    {
        if (Find(id) is not { } profile || !string.Equals(profile.Id, id, StringComparison.Ordinal))
            return;

        if (string.Equals(settings.Current.CleanupLastProfileId, id, StringComparison.Ordinal))
            return;

        settings.Current.CleanupLastProfileId = id;
        Persist();
        logging.Info($"Cleanup profile \"{profile.Name}\" is now the last used one.");
    }

    /// <summary>The ids a profile ticks in the given catalogue. An unknown id gives the Standard set.</summary>
    public IReadOnlySet<string> ResolveSelection(string id, IReadOnlyList<CleanupTarget> catalog)
    {
        CleanupProfile? user;
        lock (_lock)
            user = Stored.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));

        return CleanupProfileRules.Resolve(id, catalog, user);
    }

    /// <summary>
    /// Turns the selection older versions saved (<see cref="Models.Settings.AppSettings.CleanupSelection"/>) into a
    /// user profile, exactly once. A selection that equals Standard for this catalogue, or no selection at all,
    /// creates nothing; either way the old selection is cleared and the one-shot flag set. Returns true when a
    /// profile was created (it also becomes the last used one).
    /// </summary>
    public bool MigrateLegacySelection(IReadOnlyList<CleanupTarget> catalog)
    {
        var current = settings.Current;
        if (current.CleanupSelectionMigrated)
            return false;

        var created = false;
        var legacy = current.CleanupSelection;
        if (legacy.Count > 0)
        {
            // Same reading as the window's restore: a saved tick wins, a row never saved keeps its own default, and
            // the two rows whose "off" default is a safety decision are never restored.
            var selection = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var target in catalog)
            {
                var tick = false;
                var restored = target.Kind is not (CleanupKind.RecycleBin or CleanupKind.LeftoverInstalls)
                    && CleanupProfileRules.TryGetTick(legacy, target, out tick);
                selection[target.Id] = restored ? tick : target.DefaultEnabled;
            }

            var ticked = selection.Where(e => e.Value).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
            var standard = CleanupProfileRules.Resolve(CleanupProfileIds.Standard, catalog, null);
            if (!ticked.SetEquals(standard))
            {
                var name = Strings.Get("CleanupProfileMigratedName");
                var profile = SaveCore(name, selection);
                current.CleanupLastProfileId = profile.Id;
                created = true;
            }
        }

        legacy.Clear();
        current.CleanupSelectionMigrated = true;
        Persist();
        logging.Info(created
            ? "Cleanup: the saved selection was kept as a profile."
            : "Cleanup: the saved selection needed no profile.");
        return created;
    }

    /// <summary>Save without writing, for the migration, which writes once at its end. A taken name gets a number.</summary>
    private CleanupProfile SaveCore(string name, Dictionary<string, bool> selection)
    {
        lock (_lock)
        {
            var unique = name;
            for (var n = 2; Stored.Any(p => string.Equals(p.Name, unique, StringComparison.CurrentCultureIgnoreCase)); n++)
                unique = $"{name} {n}";

            var profile = new CleanupProfile
            {
                Id = CleanupProfileIds.NewUserId(),
                Name = unique,
                Selection = selection,
                CreatedAt = DateTimeOffset.UtcNow,
            };
            Stored.Add(profile);
            return profile;
        }
    }

    /// <summary>True when the name is one of the built-in profiles' (their id or their localised name in any app language, ignoring case), so the name dialog can refuse it before <see cref="Save"/> would. Every language counts: a profile named in another language than the one showing now would otherwise collide with the built-in one after a language switch.</summary>
    public static bool IsBuiltInName(string name)
    {
        if (string.Equals(name, CleanupProfileIds.Standard, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, CleanupProfileIds.Thorough, StringComparison.OrdinalIgnoreCase))
            return true;
        foreach (var key in new[] { "CleanupProfileStandard", "CleanupProfileThorough" })
        {
            if (string.Equals(name, Strings.Get(key), StringComparison.CurrentCultureIgnoreCase))
                return true;
            foreach (var language in LocalizationService.SupportedLanguages)
            {
                if (string.Equals(name, Strings.Get(key, CultureInfo.GetCultureInfo(language)), StringComparison.CurrentCultureIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    /// <summary>A failed write never loses the change for this session and never crashes the caller.</summary>
    private void Persist()
    {
        try
        {
            settings.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or ArgumentException)
        {
            logging.Error("Failed to save settings.json", ex);
        }
    }
}

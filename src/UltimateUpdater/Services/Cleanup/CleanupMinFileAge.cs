namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The user-adjustable "only files older than" age of the temp and cache rows. One place decides which rows
/// can be adjusted and how far; the app builds its catalogue through it and the elevated worker builds the
/// same catalogue through it again from the pipe's numbers, so a hostile value can never go below the bound
/// of its row (a temp file younger than an hour may belong to a running installer).
/// </summary>
internal static class CleanupMinFileAge
{
    /// <summary>The longest age a row accepts: thirty days.</summary>
    internal const int MaxHours = 720;

    /// <summary>The shortest age of a temp row: one hour.</summary>
    internal const int TempMinHours = 1;

    /// <summary>The shortest age of a cache row: none.</summary>
    internal const int CacheMinHours = 0;

    /// <summary>The lowest hours value the row accepts, or null when the row's age is not adjustable. Only the
    /// file-deleting rows at the catalogue's temp or cache age qualify; the driver installer folders stay fixed.</summary>
    internal static int? LowerBoundHours(CleanupTarget target)
    {
        if (target.Kind is not (CleanupKind.Directories or CleanupKind.AppCacheSweep) || target.DriverInstallerFolders)
            return null;

        var age = target.MinFileAgeDefault ?? target.MinFileAge;
        if (age == CleanupCatalog.TempMinFileAge)
            return TempMinHours;

        return age == CleanupCatalog.CacheMinFileAge ? CacheMinHours : null;
    }

    /// <summary>Whether the row's age can be set by the user.</summary>
    internal static bool IsAdjustable(CleanupTarget target) => LowerBoundHours(target) is not null;

    /// <summary>The value brought into the row's bounds.</summary>
    internal static int Clamp(int hours, int lowerBound) => Math.Clamp(hours, lowerBound, MaxHours);

    /// <summary>The settings dictionary without null keys or negative values (a file edited by hand); the per-row
    /// lower bound is applied where the row is known, see <see cref="Apply"/>.</summary>
    internal static Dictionary<string, int> Normalize(IReadOnlyDictionary<string, int>? hours)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (hours is null)
            return result;

        foreach (var (id, value) in hours)
        {
            if (!string.IsNullOrWhiteSpace(id))
                result[id] = Math.Clamp(value, 0, MaxHours);
        }

        return result;
    }

    /// <summary>The target with its age taken from <paramref name="hours"/> when the row is adjustable and has an
    /// entry; always remembers the catalogue's own age so the row can say what "default" is and keeps its bounds.</summary>
    internal static CleanupTarget Apply(CleanupTarget target, IReadOnlyDictionary<string, int>? hours)
    {
        if (LowerBoundHours(target) is not { } lower)
            return target;

        var catalogue = target.MinFileAgeDefault ?? target.MinFileAge;
        if (hours is null || !hours.TryGetValue(target.Id, out var chosen))
            return target with { MinFileAgeDefault = catalogue };

        return target with
        {
            MinFileAgeDefault = catalogue,
            MinFileAge = TimeSpan.FromHours(Clamp(chosen, lower)),
        };
    }

    /// <summary>Applies <see cref="Apply"/> to a whole catalogue.</summary>
    internal static IReadOnlyList<CleanupTarget> ApplyAll(
        IReadOnlyList<CleanupTarget> targets, IReadOnlyDictionary<string, int>? hours) =>
        targets.Select(target => Apply(target, hours)).ToList();
}

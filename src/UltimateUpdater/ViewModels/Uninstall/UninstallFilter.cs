using System.Collections.Frozen;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

public sealed record UninstallFilter
{
    private const int BytesPerMegabyte = 1024 * 1024;

    public IReadOnlySet<CleanupRiskLevel> Risks { get; init; } = FrozenSet<CleanupRiskLevel>.Empty;
    public IReadOnlySet<UninstallEntryKind> Kinds { get; init; } = FrozenSet<UninstallEntryKind>.Empty;
    public bool InstalledLast30Days { get; init; }
    public long? MinSizeMegabytes { get; init; }
    public bool SuggestedOnly { get; init; }
    public bool ShowSystemEntries { get; init; }

    public bool IsActive => ActiveCount > 0;

    public int ActiveCount =>
        (Risks.Count > 0 ? 1 : 0)
        + (Kinds.Count > 0 ? 1 : 0)
        + (InstalledLast30Days ? 1 : 0)
        + (MinSizeMegabytes is not null ? 1 : 0)
        + (SuggestedOnly ? 1 : 0)
        + (ShowSystemEntries ? 1 : 0);

    public bool Passes(UninstallRowViewModel row, DateOnly today, ISet<string> suggestedKeys) =>
        (Risks.Count == 0 || Risks.Contains(row.RiskLevel))
        && (Kinds.Count == 0 || Kinds.Contains(row.Entry.Kind))
        && (!InstalledLast30Days || (row.InstallDate is { } date && date.DayNumber >= today.DayNumber - 30))
        && (MinSizeMegabytes is not { } megabytes || (row.SizeBytes is { } bytes && bytes >= (decimal)megabytes * BytesPerMegabyte))
        && (!SuggestedOnly || suggestedKeys.Contains(row.Entry.Key));
}

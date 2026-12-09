using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// Ignore and snooze: which updates are hidden by the user, and for how long.
public partial class MainViewModel
{
    /// <summary>An update is ignored by package (all versions) or by the exact available version. The version key keeps a winget "phantom" upgrade (a version that reappears after it installs) gone until a really newer one shows up.</summary>
    private bool IsIgnored(UpdateItem item) =>
        _settings.Current.Excludes.Contains(PackageKey(item))
        || (!string.IsNullOrEmpty(item.AvailableVersion) && _settings.Current.Excludes.Contains(VersionKey(item)));

    /// <summary>The same package-or-version key shape as <see cref="IsIgnored"/>, over the <c>Snoozed</c> dictionary instead of <c>Excludes</c>.</summary>
    private bool IsSnoozed(UpdateItem item) => SnoozedUntilFor(item) is not null;

    private DateTimeOffset? SnoozedUntilFor(UpdateItem item)
    {
        if (TryGetActiveSnooze(PackageKey(item), out var packageUntil))
            return packageUntil;

        if (!string.IsNullOrEmpty(item.AvailableVersion) && TryGetActiveSnooze(VersionKey(item), out var versionUntil))
            return versionUntil;

        return null;
    }

    /// <summary>Passive expiry, like <see cref="EnrichmentCache.TryGet"/>: an entry past its due date is dropped as soon as anything looks at it, so a snooze reappears without an app restart. <see cref="SettingsService"/> sweeps on load; this covers the app staying open across the due date.</summary>
    private bool TryGetActiveSnooze(string key, out DateTimeOffset until)
    {
        if (_settings.Current.Snoozed.TryGetValue(key, out until))
        {
            if (until > DateTimeOffset.UtcNow)
                return true;

            _settings.Current.Snoozed.Remove(key);
        }

        until = default;
        return false;
    }

    /// <summary>Applies the persisted snooze state to a row and its children (Steam's game rows), at the level <c>IsIgnored</c> is applied in <see cref="DrainPendingItems"/>. It also makes an expired snooze reappear on the next scan even when the "unchanged, keep the row" fast path would skip it.</summary>
    private void ApplySnoozeState(UpdateRowViewModel row)
    {
        var until = SnoozedUntilFor(row.Item);
        row.IsSnoozed = until is not null;
        row.SnoozedUntil = until;

        foreach (var child in row.Children)
            ApplySnoozeState(child);
    }

    /// <summary>The note the ignore list shows for a new ignore: the program's name, its source and today.</summary>
    private ExcludeInfo ExcludeInfoFor(UpdateItem item) => new(item.Name, item.SourceId, _clock.GetUtcNow());

    /// <summary>Ignore this exact available version: "source:id@version".</summary>
    private static string VersionKey(UpdateItem item) => $"{item.SourceId}:{item.Id}@{item.AvailableVersion}";

    /// <summary>Ignore the package whatever its version: "source:id". Also the row-reconcile identity.</summary>
    private static string PackageKey(UpdateItem item) => $"{item.SourceId}:{item.Id}";

    /// <summary>Raised after a row action changed the ignore list (ignore, ignore all versions, un-ignore, or a snooze that replaced an ignore), so an open ignore list dialog re-reads it.</summary>
    public event Action? IgnoreMarksChanged;

    /// <summary>Toggle: ignore this version of an update, or show an ignored one again. The row leaves the table at once unless "show ignored" is on (then it stays, marked); either way only the flag, the persisted list and the counts change, the row object is never removed. Un-ignoring clears both key forms.</summary>
    [RelayCommand]
    private void Ignore(UpdateRowViewModel? row)
    {
        if (row is null)
            return;

        List<RowMarks>? before = null;
        if (IsIgnored(row.Item))
        {
            _settings.Current.RemoveExclude(PackageKey(row.Item));
            _settings.Current.RemoveExclude(VersionKey(row.Item));
            row.IsIgnored = false;
            row.IsIgnoredAllVersions = false;
        }
        else
        {
            before = CaptureMarks([row]);
            MarkIgnored(row);
        }

        ReseatInVisible(row);
        Persist();
        IgnoreMarksChanged?.Invoke();
        ApplyFilter();
        RefreshHeader();

        if (before is not null)
            ShowUndoFor(before, UndoIgnoredText([row]));
    }

    /// <summary>The in-memory half of ignoring one row (no persisting, no refresh), shared by <see cref="Ignore"/> and the bulk action.</summary>
    private void MarkIgnored(UpdateRowViewModel row)
    {
        // A manual-open row (launcher, store, even Steam with build ids) has no per-version ignore and is ignored as a whole package; real update rows ignore the current version.
        var wholePackage = string.IsNullOrEmpty(row.Item.AvailableVersion) || row.IsManualOnly;
        var key = wholePackage ? PackageKey(row.Item) : VersionKey(row.Item);
        _settings.Current.AddExclude(key, ExcludeInfoFor(row.Item));
        row.IsIgnored = true;
        row.IsIgnoredAllVersions = wholePackage;

        // Ignore and Snooze are mutually exclusive, or a row could be marked both "never tell me" and "tell me on a date".
        ClearSnooze(row);
    }

    /// <summary>Ignores every version of this package (the row menu's "Ignore all versions").</summary>
    void IRowActions.IgnoreAllVersions(UpdateRowViewModel row)
    {
        var before = CaptureMarks([row]);

        // The package-wide key supersedes any single-version one.
        _settings.Current.RemoveExclude(VersionKey(row.Item));
        _settings.Current.AddExclude(PackageKey(row.Item), ExcludeInfoFor(row.Item));

        row.IsIgnored = true;
        row.IsIgnoredAllVersions = true;
        ClearSnooze(row);

        ReseatInVisible(row);
        Persist();
        IgnoreMarksChanged?.Invoke();
        ApplyFilter();
        RefreshHeader();

        ShowUndoFor(before, UndoIgnoredText([row]));
    }

    /// <summary>"Remind me later" for a fixed duration (day, week, month). Clears any Ignore on the row first: the two are mutually exclusive.</summary>
    void IRowActions.Snooze(UpdateRowViewModel row, string duration)
    {
        MarkSnoozed(row, duration);

        // IsIgnored is a sort key and the view does not sort live: a row that was ignored (and parked among the ignored rows) goes back to its sorted place.
        ReseatInVisible(row);
        Persist();
        IgnoreMarksChanged?.Invoke();
        ApplyFilter();
        RefreshHeader();
    }

    /// <summary>The in-memory half of snoozing one row (no persisting, no refresh), shared by the row menu and the bulk action.</summary>
    private void MarkSnoozed(UpdateRowViewModel row, string duration)
    {
        _settings.Current.RemoveExclude(PackageKey(row.Item));
        _settings.Current.RemoveExclude(VersionKey(row.Item));
        row.IsIgnored = false;
        row.IsIgnoredAllVersions = false;

        // The same package-or-version split as Ignore: a manual-open row snoozes as a whole package, a real update row just the version on offer.
        var wholePackage = string.IsNullOrEmpty(row.Item.AvailableVersion) || row.IsManualOnly;
        var key = wholePackage ? PackageKey(row.Item) : VersionKey(row.Item);
        // Clear the other key form too, so a package-wide snooze leaves no stale per-version one that would keep matching after it expires.
        _settings.Current.Snoozed.Remove(wholePackage ? VersionKey(row.Item) : PackageKey(row.Item));

        var until = DateTimeOffset.UtcNow + SnoozeDuration(duration);
        _settings.Current.Snoozed[key] = until;
        row.IsSnoozed = true;
        row.SnoozedUntil = until;
    }

    /// <summary>"Show again now" clears a snooze early.</summary>
    void IRowActions.Unsnooze(UpdateRowViewModel row)
    {
        ClearSnooze(row);

        Persist();
        ApplyFilter();
        RefreshHeader();
    }

    private void ClearSnooze(UpdateRowViewModel row)
    {
        _settings.Current.Snoozed.Remove(PackageKey(row.Item));
        _settings.Current.Snoozed.Remove(VersionKey(row.Item));
        row.IsSnoozed = false;
        row.SnoozedUntil = null;
    }

    /// <summary>Flat day counts rather than calendar arithmetic, like the app's other day-based settings (HistoryRetentionDays, LogSettings.RetentionDays, the enrichment cache TTL): a snooze due date needs no calendar precision.</summary>
    private static TimeSpan SnoozeDuration(string duration) => duration switch
    {
        "week" => TimeSpan.FromDays(7),
        "month" => TimeSpan.FromDays(30),
        _ => TimeSpan.FromDays(1),
    };

    /// <summary>"Try normally again": the only way back from <see cref="RowInstallState.NeedsManualWork"/>; clears the row's flag and the persisted tally.</summary>
    void IRowActions.ResetPersistentFailure(UpdateRowViewModel row)
    {
        _settings.Current.PersistentFailures.Remove(PackageKey(row.Item));
        row.InstallState = RowInstallState.Idle;
        row.InstallErrorDetail = null;
        row.InstallStatusText = null;

        Persist();
        ApplyFilter();
        RefreshHeader();
    }
}

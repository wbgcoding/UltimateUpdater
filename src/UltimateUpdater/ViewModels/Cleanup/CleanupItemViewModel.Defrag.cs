using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// A drive optimisation row: when Windows last optimised the drive, and a quiet "not needed right now" after a recent run.
public sealed partial class CleanupItemViewModel
{
    private DateTime? _optimizedAt;
    private DateTime _optimizedNow;

    /// <summary>True once the event log was asked; until then the row says nothing rather than "no record".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsDefragLine), nameof(DefragLastRunText), nameof(ShowsDefragNotNeeded))]
    private bool defragChecked;

    /// <summary>Only a drive optimisation row ever shows the line and the capsule.</summary>
    public bool ShowsDefragLine => DefragChecked && Target.Kind == CleanupKind.Defragmentation;

    /// <summary>Recent enough that Windows needs nothing more right now. The row stays tickable.</summary>
    public bool ShowsDefragNotNeeded => ShowsDefragLine && DriveOptimizationHistory.IsRecent(_optimizedAt, _optimizedNow);

    public string DefragNotNeededText => LocalizationService.Instance["CleanupDefragNotNeeded"];

    /// <summary>"Windows optimised this drive 3 days ago.", or the sentence that no run was found.</summary>
    public string DefragLastRunText => !ShowsDefragLine
        ? string.Empty
        : _optimizedAt is not { } at
            ? LocalizationService.Instance["CleanupDefragNeverRun"]
            : string.Format(
                CultureInfo.CurrentUICulture,
                LocalizationService.Instance["CleanupDefragLastRun"],
                RelativeDay(at, _optimizedNow));

    /// <summary>Called by the window's view model once the event log was read; <paramref name="now"/> is the window's clock.</summary>
    internal void ApplyLastOptimized(DateTime? optimizedAt, DateTime now)
    {
        _optimizedAt = optimizedAt;
        _optimizedNow = now;
        DefragChecked = true;
        OnPropertyChanged(nameof(ShowsDefragLine));
        OnPropertyChanged(nameof(DefragLastRunText));
        OnPropertyChanged(nameof(ShowsDefragNotNeeded));
    }

    /// <summary>"today", "yesterday" or "N days ago", counted in calendar days of the local time.</summary>
    internal static string RelativeDay(DateTime at, DateTime now)
    {
        var days = Math.Max(0, (now.Date - at.Date).Days);
        return days switch
        {
            0 => LocalizationService.Instance["CleanupToday"],
            1 => LocalizationService.Instance["CleanupYesterday"],
            _ => string.Format(CultureInfo.CurrentUICulture, LocalizationService.Instance["CleanupDaysAgo"], days),
        };
    }
}

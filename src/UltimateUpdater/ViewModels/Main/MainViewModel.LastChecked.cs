using System.Globalization;
using System.Windows.Threading;

namespace UltimateUpdater.ViewModels.Main;

/// <summary>The "Checked today at 14:32" line of the scan status strip: when the last complete scan ended, worded by how long ago that was.</summary>
public partial class MainViewModel
{
    private DispatcherTimer? _lastCheckedTimer;

    /// <summary>The wording shown under the headline; empty until a scan has completed once (this run or an earlier one).</summary>
    public string LastCheckedText => FormatLastChecked(_settings.Current.Ui.LastScanCompleted);

    public bool HasLastChecked => _settings.Current.Ui.LastScanCompleted is not null;

    /// <summary>The line is the status strip's own; while the strip already shows a cached-result or offline banner the line stays out, since the banner says the same thing about the table.</summary>
    public bool ShowLastChecked => HasLastChecked && !HasCachedResult && !HasConnectionBanner;

    internal string FormatLastChecked(DateTimeOffset? completed)
    {
        if (completed is not { } value)
            return string.Empty;

        var culture = CultureInfo.CurrentUICulture;
        var zone = _clock.LocalTimeZone;
        var local = TimeZoneInfo.ConvertTime(value, zone);
        var today = TimeZoneInfo.ConvertTime(_clock.GetUtcNow(), zone).Date;

        if (local.Date == today)
            return string.Format(Loc["LastCheckedToday"], local.ToString("t", culture));

        if (local.Date == today.AddDays(-1))
            return string.Format(Loc["LastCheckedYesterday"], local.ToString("t", culture));

        return string.Format(Loc["LastCheckedDate"], local.ToString("g", culture));
    }

    /// <summary>Remembers that a scan just ran to the end. Saved with the other settings, so the line survives a restart.</summary>
    private void RecordScanCompleted()
    {
        _settings.Current.Ui.LastScanCompleted = _clock.GetUtcNow();
        Persist();
        RaiseLastChecked();
    }

    private void RaiseLastChecked()
    {
        OnPropertyChanged(nameof(LastCheckedText));
        OnPropertyChanged(nameof(HasLastChecked));
        OnPropertyChanged(nameof(ShowLastChecked));
    }

    /// <summary>Re-words the line once a minute, which also moves "today" to "yesterday" after midnight without a new scan.</summary>
    private void StartLastCheckedTimer()
    {
        _lastCheckedTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMinutes(1),
        };
        _lastCheckedTimer.Tick += (_, _) => RaiseLastChecked();
        _lastCheckedTimer.Start();
    }
}

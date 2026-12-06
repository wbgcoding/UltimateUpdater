using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;

namespace UltimateUpdater.ViewModels.Main;

// The row's install state: failure tally, downgrade and reinstall flags, transfer figures and the mapping of worker status.
public partial class UpdateRowViewModel : ObservableObject
{
    /// <summary>How many times in a row the same classified failure has happened (mirrors <c>PersistentFailureRecord.Count</c>), kept for the hint text.</summary>
    [ObservableProperty]
    private int persistentFailureAttempts;

    partial void OnPersistentFailureAttemptsChanged(int value) => OnPropertyChanged(nameof(PersistentFailureHintText));

    /// <summary>The tally behind <see cref="PersistentFailureAttempts"/> counts installs that finished with
    /// the version unchanged, not failures: the hint and the state tooltip then say so.</summary>
    [ObservableProperty]
    private bool persistentTallyIsUnchanged;

    partial void OnPersistentTallyIsUnchangedChanged(bool value)
    {
        OnPropertyChanged(nameof(PersistentFailureHintText));
        OnPropertyChanged(nameof(InstallStateTooltip));
    }

    /// <summary>
    /// The version a rollback would install: the FromVersion of this package's last successful install
    /// history entry. Null when the source cannot pin a version
    /// (<see cref="Services.Sources.IUpdateSource.SupportsVersionPinning"/>), no such install is on record, or
    /// it did not know its previous version. Set by <see cref="MainViewModel"/> after every scan.
    /// </summary>
    [ObservableProperty]
    private string? downgradeTargetVersion;

    partial void OnDowngradeTargetVersionChanged(string? value)
    {
        OnPropertyChanged(nameof(ShowDowngradeButton));
        OnPropertyChanged(nameof(DowngradeHeader));
        DowngradeCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Set once the old version of a reinstall is gone and only the fresh install is left, so a retry repeats just that install.</summary>
    [ObservableProperty]
    private bool pendingFreshInstall;

    /// <summary>Set when the removal step of a reinstall failed, so Retry reruns the whole flow rather than a plain removal. Cleared by every new run.</summary>
    internal bool ReinstallRemovalFailed { get; set; }

    /// <summary>The scope ("user" or "machine") the program had before its reinstall removed it; null = not known.</summary>
    internal string? PendingFreshInstallScope { get; set; }

    partial void OnPendingFreshInstallChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowReinstallButton));
        OnPropertyChanged(nameof(FailureLine));
        OnPropertyChanged(nameof(InstallFailedTooltip));
        ReinstallCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Set while the interactive retry runs this row: winget's own UI drives, so the percentage is meaningless and the row shows a label instead.</summary>
    [ObservableProperty]
    private bool isRunningInteractively;

    partial void OnIsRunningInteractivelyChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowInteractiveRunningLabel));
        OnPropertyChanged(nameof(ShowRunningProgress));
    }

    /// <summary>Throughput, derived from the change between two byte reports; it only appears when the tool reports bytes.</summary>
    private DateTimeOffset _lastByteSampleAt;
    private long _lastByteSample;

    [ObservableProperty]
    private long? bytesReceived;

    [ObservableProperty]
    private long? bytesTotal;

    [ObservableProperty]
    private double bytesPerSecond;

    /// <summary>True once the driving tool reported a real figure (a non-zero percent or any byte count); until then the bar is indeterminate, never an invented percentage.</summary>
    private bool _hasRealProgress;

    /// <summary>Public read of <see cref="_hasRealProgress"/>: the install band draws a wandering shine while no running row has a real figure.</summary>
    public bool HasRealProgress => _hasRealProgress;

    public void ApplyInstallStatus(InstallItemStatus status)
    {
        // A new attempt starts from nothing: a bare 0 % line would otherwise be ignored and keep the failed attempt's figure.
        if (status.IsAwaitingRetry)
        {
            _hasRealProgress = false;
            InstallPercent = 0;
            BytesReceived = null;
            BytesTotal = null;
            BytesPerSecond = 0;
            _lastByteSampleAt = default;
            _lastByteSample = 0;
            ResetPhase();
            _runStartedAt = Clock();
        }

        status = TrackPhase(status);

        InstallStatusText = status.Error ?? status.Status;
        if (status.Detail is not null)
            InstallErrorDetail = status.Detail;
        // Stuck and HandedOff carry their explanation in Status only; without this the error-detail button has nothing to show.
        else if (status.IsManualHandoff || status.IsNotApplicable)
            InstallErrorDetail = status.Error ?? status.Status;
        UpdateTransfer(status);

        // A bare status line (percent 0, no bytes) must not reset the row to 0; only a real reading takes over the bar.
        if (status.Percent > 0 || status.BytesTotal is > 0 || status.BytesReceived is > 0)
        {
            _hasRealProgress = true;
            InstallPercent = status.Percent;
        }

        InstallState = status.IsManualHandoff
            ? RowInstallState.HandedOff
            : status.IsNotApplicable
            ? RowInstallState.Stuck
            : status.IsCancelled
            ? RowInstallState.Cancelled
            : status.Success switch
            {
                true => RowInstallState.Succeeded,
                false => RowInstallState.Failed,
                null => RowInstallState.Running,
            };

        if (status.Success == true || status.IsCancelled)
            InstallPercent = 100;

        // sticky: a later bare status must not clear a reboot the install already reported
        if (status.RebootRequired)
            NeedsReboot = true;

        // sticky, same reason: the "result" message carries this, a later bare progress line must not clear it
        if (status.VersionUnchanged)
        {
            VersionUnchanged = true;
            VersionUnchangedCount = status.VersionUnchangedCount;
        }

        NotifyPhaseChanged();
    }

    /// <summary>The item installed but a reboot is pending (winget 3010/1641). Not a failure, a note.</summary>
    [ObservableProperty]
    private bool needsReboot;

    /// <summary>The source's post-install re-check found the same version as before the run. Not a failure; sticky like <see cref="NeedsReboot"/>.</summary>
    [ObservableProperty]
    private bool versionUnchanged;

    /// <summary>How many times this item ended unchanged for the same versions, this run included (<see cref="InstallItemStatus.VersionUnchangedCount"/>); 0 while not unchanged.</summary>
    [ObservableProperty]
    private int versionUnchangedCount;

    partial void OnVersionUnchangedCountChanged(int value)
    {
        OnPropertyChanged(nameof(VersionUnchangedTooltip));
        OnPropertyChanged(nameof(InstallStateTooltip));
    }

    /// <summary>The row is a Store (MSIX) app: winget registers the update and Windows applies it once the app is closed, so "version unchanged" is a wait there.</summary>
    [ObservableProperty]
    private bool isPackagedApp;

    partial void OnIsPackagedAppChanged(bool value)
    {
        OnPropertyChanged(nameof(VersionUnchangedText));
        OnPropertyChanged(nameof(VersionUnchangedTooltip));
        OnPropertyChanged(nameof(InstallStateTooltip));
    }

    private void UpdateTransfer(InstallItemStatus status)
    {
        if (status.BytesTotal is null && status.BytesReceived is null)
            return;

        var now = DateTimeOffset.UtcNow;
        var received = status.BytesReceived ?? 0;

        if (_lastByteSampleAt != default && received > _lastByteSample)
        {
            var seconds = (now - _lastByteSampleAt).TotalSeconds;
            if (seconds > 0.2)
            {
                BytesPerSecond = (received - _lastByteSample) / seconds;
                _lastByteSampleAt = now;
                _lastByteSample = received;
            }
        }
        else
        {
            _lastByteSampleAt = now;
            _lastByteSample = received;
        }

        BytesReceived = status.BytesReceived;
        BytesTotal = status.BytesTotal;
    }

    partial void OnIsIgnoredChanged(bool value)
    {
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(ShowInstallButton));
        OnPropertyChanged(nameof(ShowOpenButton));
        OnPropertyChanged(nameof(ShowUnignoreButton));
        OnPropertyChanged(nameof(ShowRetryButton));
        OnPropertyChanged(nameof(ShowDowngradeButton));
        OnPropertyChanged(nameof(ShowStateLabel));
        OnPropertyChanged(nameof(ShowStateWord));
        OnPropertyChanged(nameof(ShowPersistentFailureHint));
        OnPropertyChanged(nameof(IgnoreHeader));
        OnPropertyChanged(nameof(IgnoreSimpleHeader));
        OnPropertyChanged(nameof(ShowSnoozeMenu));
        InstallCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowResetAndRetryButton));
        OnPropertyChanged(nameof(ShowStateWord));
        ResetAndRetryCommand.NotifyCanExecuteChanged();
        DowngradeCommand.NotifyCanExecuteChanged();
        if (value)
            IsSelected = false;
    }

    partial void OnIsIgnoredAllVersionsChanged(bool value)
    {
        OnPropertyChanged(nameof(IgnoredBadgeLabel));
        OnPropertyChanged(nameof(ShowIgnoreAllEntry));
    }

    partial void OnIsSnoozedChanged(bool value)
    {
        OnPropertyChanged(nameof(CanInstall));
        OnPropertyChanged(nameof(ShowInstallButton));
        OnPropertyChanged(nameof(ShowSnoozeMenu));
        OnPropertyChanged(nameof(ShowUnsnoozeEntry));
        OnPropertyChanged(nameof(ShowRetryButton));
        OnPropertyChanged(nameof(ShowResetAndRetryButton));
        OnPropertyChanged(nameof(ShowStateWord));
        InstallCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        ResetAndRetryCommand.NotifyCanExecuteChanged();
        if (value)
            IsSelected = false;
    }

    partial void OnSnoozedUntilChanged(DateTimeOffset? value) => OnPropertyChanged(nameof(SnoozedBadgeLabel));

    partial void OnWasUninstalledChanged(bool value)
    {
        OnPropertyChanged(nameof(InstallStateText));
        OnPropertyChanged(nameof(InstallStateBrush));
    }

    partial void OnIconChanged(BitmapSource? value) => OnPropertyChanged(nameof(UsesTile));

    partial void OnBytesReceivedChanged(long? value) => OnPropertyChanged(nameof(TransferText));

    partial void OnBytesTotalChanged(long? value)
    {
        OnPropertyChanged(nameof(TransferText));
        OnPropertyChanged(nameof(HasTransfer));
    }

    partial void OnBytesPerSecondChanged(double value) => OnPropertyChanged(nameof(SpeedText));

    partial void OnInstallPercentChanged(double value)
    {
        OnPropertyChanged(nameof(InstallPercentText));
        OnPropertyChanged(nameof(RunningProgressText));
    }

    partial void OnInstallStateChanged(RowInstallState value)
    {
        OnRunningChanged(value == RowInstallState.Running);
        NotifyPhaseChanged();
        OnPropertyChanged(nameof(InstallStateText));
        OnPropertyChanged(nameof(InstallStateTooltip));
        OnPropertyChanged(nameof(InstallStateBrush));
        OnPropertyChanged(nameof(IsInstallRunning));
        OnPropertyChanged(nameof(ShowStateLabel));
        OnPropertyChanged(nameof(ShowStateWord));
        OnPropertyChanged(nameof(IsInstallFailed));
        OnPropertyChanged(nameof(IsInstallQueued));
        OnPropertyChanged(nameof(InstallFailedTooltip));
        OnPropertyChanged(nameof(FailureLine));
        OnPropertyChanged(nameof(ShowSourceText));
        OnPropertyChanged(nameof(CancelledReasonLine));
        OnPropertyChanged(nameof(ShowCancelledReason));
        OnPropertyChanged(nameof(ShowOpenButton));
        OnPropertyChanged(nameof(ShowInstallButton));
        OnPropertyChanged(nameof(ShowUnignoreButton));
        OnPropertyChanged(nameof(ShowRetryButton));
        OnPropertyChanged(nameof(ShowDowngradeButton));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(CanInstall));
        InstallCommand.NotifyCanExecuteChanged();
        RetryCommand.NotifyCanExecuteChanged();
        DowngradeCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasInstallError));
        ShowErrorDetailCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowRetryInteractiveButton));
        OnPropertyChanged(nameof(ShowReinstallButton));
        ReinstallCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowInteractiveRunningLabel));
        OnPropertyChanged(nameof(ShowRunningProgress));
        RetryInteractiveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowResetPersistentFailureEntry));
        OnPropertyChanged(nameof(ShowResetAndRetryButton));
        OnPropertyChanged(nameof(ShowStateWord));
        ResetAndRetryCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowPersistentFailureHint));
        OnPropertyChanged(nameof(ShowStopSingleButton));
        StopSingleCommand.NotifyCanExecuteChanged();

        // Untick what is done or handed off, or the selection count keeps claiming it is pending.
        if (value is RowInstallState.Succeeded or RowInstallState.HandedOff or RowInstallState.Stuck
            or RowInstallState.NeedsManualWork or RowInstallState.Cancelled)
        {
            IsSelected = false;
        }
    }

    partial void OnInstallStatusTextChanged(string? value)
    {
        OnPropertyChanged(nameof(InstallFailedTooltip));
        OnPropertyChanged(nameof(InstallStateTooltip));
        OnPropertyChanged(nameof(CancelledReasonLine));
        OnPropertyChanged(nameof(ShowCancelledReason));
        OnPropertyChanged(nameof(ShowSourceText));
    }

    partial void OnInstallErrorDetailChanged(string? value)
    {
        OnPropertyChanged(nameof(HasInstallError));
        ShowErrorDetailCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(InstallFailedTooltip));
        OnPropertyChanged(nameof(FailureLine));
        OnPropertyChanged(nameof(ShowRetryInteractiveButton));
        RetryInteractiveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowReinstallButton));
        ReinstallCommand.NotifyCanExecuteChanged();
    }
}

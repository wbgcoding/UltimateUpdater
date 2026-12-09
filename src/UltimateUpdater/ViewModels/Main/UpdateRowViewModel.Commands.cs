using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;

namespace UltimateUpdater.ViewModels.Main;

// The row's commands: the buttons and menu entries a row offers, and the handlers behind them.
public partial class UpdateRowViewModel : ObservableObject
{
    /// <summary>Confirmed by the caller (<see cref="IRowActions.Downgrade"/>) before anything runs.</summary>
    [RelayCommand(CanExecute = nameof(ShowDowngradeButton))]
    private void Downgrade() => _actions?.Downgrade(this);

    [RelayCommand(CanExecute = nameof(ShowRetryInteractiveButton))]
    private void RetryInteractive() => _actions?.RetryInteractive(this);

    [RelayCommand(CanExecute = nameof(ShowReinstallButton))]
    private void Reinstall() => _actions?.Reinstall(this);

    [RelayCommand(CanExecute = nameof(ShowStopSingleButton))]
    private void StopSingle() => _actions?.CancelSingle(this);

    [RelayCommand]
    private void Open()
    {
        if (Item.OpenTarget is { Length: > 0 } target && _logging is not null)
            UriLauncher.LaunchDetached(target, _logging);
    }

    /// <summary>Toggle: ignore this update, or (when already ignored) show it again.</summary>
    [RelayCommand]
    private void Ignore() => _onIgnore?.Invoke(this);

    [RelayCommand]
    private void IgnoreAllVersions() => _actions?.IgnoreAllVersions(this);

    /// <summary>"Always tick": adds or removes this package on the list that is ticked after every search.</summary>
    [RelayCommand]
    private void ToggleAlwaysSelect() => _actions?.ToggleAlwaysSelect(this);

    /// <summary>The submenu's three fixed durations: "day"/"week"/"month" as the CommandParameter.</summary>
    [RelayCommand]
    private void Snooze(string? duration) => _actions?.Snooze(this, duration ?? "day");

    /// <summary>Opens the ignore list window.</summary>
    [RelayCommand]
    private void ShowIgnoreList() => _actions?.ShowIgnoreList();

    /// <summary>"Show again now" on an already-snoozed row.</summary>
    [RelayCommand]
    private void Unsnooze() => _actions?.Unsnooze(this);

    /// <summary>"Try normally again", the only way out of <see cref="RowInstallState.NeedsManualWork"/>.</summary>
    [RelayCommand]
    private void ResetPersistentFailure() => _actions?.ResetPersistentFailure(this);

    /// <summary>Re-runs whatever failed on this row; a failed removal retries as a removal, never as an install.</summary>
    [RelayCommand(CanExecute = nameof(ShowRetryButton))]
    private void Retry() => RunRetry();

    /// <summary>Clears the persistent-failure flag, then runs the same retry as a Failed row.</summary>
    [RelayCommand(CanExecute = nameof(ShowResetAndRetryButton))]
    private void ResetAndRetry()
    {
        _actions?.ResetPersistentFailure(this);
        RunRetry();
    }

    private void RunRetry()
    {
        if (ReinstallRemovalFailed)
            _actions?.Reinstall(this); // the reinstall's removal failed: redo the whole reinstall, not a bare removal
        else if (PendingFreshInstall)
            _actions?.RetryFreshInstall(this); // the old version is already gone: only the install is left
        else if (WasUninstalled)
            _actions?.Uninstall(this);
        else if (LastDowngradeTarget is { Length: > 0 } target)
            _actions?.RetryDowngrade(this, target); // a plain install would upgrade: the opposite of the ask
        else
            _actions?.InstallSingle(this);
    }

    /// <summary>The version the last run rolled back to, or null for an ordinary install; set by the rollback path so Retry repeats what failed.</summary>
    internal string? LastDowngradeTarget { get; set; }

    /// <summary>The executable that starts this program, resolved in the background from the uninstall registry. Null until resolved or when none is found.</summary>
    [ObservableProperty]
    private string? launchTargetPath;

    partial void OnLaunchTargetPathChanged(string? value)
    {
        OnPropertyChanged(nameof(CanStart));
        StartCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Whether the row can launch the installed program: the source knows how, or an executable was resolved.</summary>
    public bool CanStart => (_actions?.CanStart(Item) ?? false) || !string.IsNullOrEmpty(LaunchTargetPath);

    /// <summary>Whether the item can be removed: its source has a removal of its own, or the row maps to exactly one installed program the uninstaller can remove (<see cref="IRowActions.CanUninstallMapped"/>).</summary>
    public bool CanUninstall => (_actions?.CanUninstall(Item) ?? false) || (_actions?.CanUninstallMapped(this) ?? false);

    /// <summary>The row's context menu opened: a row that could map to an installed program has that looked up now, not while the table was built.</summary>
    public void OnContextMenuOpened() => _actions?.LoadUninstallMapping(this);

    /// <summary>The installed programs became known: the row asks again whether it can be removed.</summary>
    internal void RefreshUninstallAvailability()
    {
        OnPropertyChanged(nameof(CanUninstall));
        UninstallCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    private void Start() => _actions?.Start(this);

    [RelayCommand(CanExecute = nameof(CanUninstall))]
    private void Uninstall() => _actions?.Uninstall(this);

    [RelayCommand(CanExecute = nameof(CanInstall))]
    private void Install() => _actions?.InstallSingle(this);

    /// <summary>Enter-key equivalent of the row's primary button: whichever one is showing, in the action column's own precedence. A Steam child falls through to <see cref="CanStart"/>.</summary>
    public void ExecuteDefaultAction()
    {
        if (ShowInstallButton && InstallCommand.CanExecute(null))
            InstallCommand.Execute(null);
        else if (ShowOpenButton && OpenCommand.CanExecute(null))
            OpenCommand.Execute(null);
        else if (ShowRetryButton && RetryCommand.CanExecute(null))
            RetryCommand.Execute(null);
        else if (ShowUnignoreButton && IgnoreCommand.CanExecute(null))
            IgnoreCommand.Execute(null);
        else if (CanStart && StartCommand.CanExecute(null))
            StartCommand.Execute(null);
    }

    public void BeginInstall()
    {
        LastDowngradeTarget = null;
        InstallState = RowInstallState.Queued;
        InstallPercent = 0;
        InstallStatusText = null;
        InstallErrorDetail = null;
        _hasRealProgress = false;
        ResetPhase();
        // A retry starts from nothing: stale byte counts and throughput must not feed the next speed reading.
        BytesReceived = null;
        BytesTotal = null;
        BytesPerSecond = 0;
        _lastByteSampleAt = default;
        _lastByteSample = 0;
        NeedsReboot = false;
        VersionUnchanged = false;
        VersionUnchangedCount = 0;
        // An install claims the row: a failed removal now being installed must not report "Uninstalled" on success.
        WasUninstalled = false;
        ReinstallRemovalFailed = false;
    }

    /// <summary>The row was queued but never got its turn (the batch was stopped): back to idle with the reason on it.</summary>
    public void MarkNotInstalled(string reason)
    {
        InstallState = RowInstallState.Idle;
        InstallPercent = 0;
        InstallStatusText = reason;
        _hasRealProgress = false;
        ResetPhase();
    }

    /// <summary>Opens the raw failure text in the error-details window on request. The row raises it; the main view model owns showing the window.</summary>
    [RelayCommand(CanExecute = nameof(HasInstallError))]
    private void ShowErrorDetail()
    {
        if (string.IsNullOrWhiteSpace(InstallErrorDetail))
            return;

        _onShowErrorDetail?.Invoke(this);
    }
}

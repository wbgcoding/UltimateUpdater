using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.Main;

// What the tray icon says about the machine: the count behind the menu's first line.
public partial class MainViewModel
{
    private TrayStatus _trayStatus = TrayStatus.NotChecked;

    /// <summary>Raised on the UI thread when the numbers the tray shows changed: after a scan, an ignore or snooze, and as a run finishes rows.</summary>
    public event Action<TrayStatus>? TrayStatusChanged;

    /// <summary>The numbers the headline counts (installable rows, plus those queued or running), so the tray never promises more than the table lists.</summary>
    internal TrayStatus CurrentTrayStatus()
    {
        static bool Counts(UpdateRowViewModel u) => u.Item.CanInstall
            && (u.CanInstall || u.InstallState is RowInstallState.Queued or RowInstallState.Running);

        var updates = VisibleUpdates(Counts);
        // While a run installs the tooltip shows its progress instead of the count.
        var installing = IsInstalling && InstallTotalCount > 0;
        return new TrayStatus(
            HasScanResult, updates.Count, updates.Count(u => u.IsCritical),
            installing ? InstallDoneCount : 0, installing ? InstallTotalCount : 0);
    }

    /// <summary>Recomputes the tray numbers and tells the tray only when they changed (the scan drain refreshes the header five times a second).</summary>
    private void RefreshTrayStatus()
    {
        var status = CurrentTrayStatus();
        if (status == _trayStatus)
            return;

        _trayStatus = status;
        TrayStatusChanged?.Invoke(status);
    }
}

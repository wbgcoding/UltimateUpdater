using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// Install restart handling: the banner, the restart dialog and the restart itself.
public partial class MainViewModel
{
    /// <summary>Rows whose restart request was already announced. A takeover run keeps the previous batch's rows in <see cref="InstallBatch"/> until its side uninstall ends, so without this the next batch's end would announce the same package twice.</summary>
    private readonly HashSet<UpdateRowViewModel> _rebootReported = [];

    /// <summary>Rows that asked for a restart while a batch still ran, held back for the dialog at its end so the request is not lost.</summary>
    private readonly HashSet<UpdateRowViewModel> _rebootDeferred = [];

    /// <summary>Raises the restart banner for every row still waiting for a restart, and the dialog (or a balloon when the window is hidden) once for rows not announced before. Called when a batch or a solo activity (downgrade, uninstall, reinstall, retry) ends.</summary>
    private void ReportRebootsFor(IEnumerable<UpdateRowViewModel> rows)
    {
        // A row that started over no longer asks for a restart; if it asks again it is news again.
        _rebootReported.RemoveWhere(r => !r.NeedsReboot);
        _rebootDeferred.RemoveWhere(r => !r.NeedsReboot);

        var rebooting = rows.Where(r => r.NeedsReboot).ToList();

        // Another activity still owns the install machinery (a batch with a side uninstall or table-row removal ending beside it): "Restart now" would cut its installs off. The banner goes up, the dialog waits for the activity's own end, which reports these rows too.
        if (_installActivityRunning)
        {
            foreach (var row in rebooting.Where(r => !_rebootReported.Contains(r)))
                _rebootDeferred.Add(row);
            if (_rebootDeferred.Count > 0)
                ShowRebootNotice(_rebootReported.Count + _rebootDeferred.Count);
            return;
        }

        foreach (var row in _rebootDeferred.Where(r => !rebooting.Contains(r)).ToList())
            rebooting.Add(row);
        _rebootDeferred.Clear();

        if (rebooting.Count == 0)
            return;

        var fresh = rebooting.Where(_rebootReported.Add).ToList();
        ShowRebootNotice(_rebootReported.Count);

        if (fresh.Count > 0)
            ShowRebootDialogIfNeeded(fresh.Select(r => r.Name).ToList());
    }

    [ObservableProperty]
    private bool rebootRequiredNotice;

    private int _rebootPendingCount;

    /// <summary>Built on every read from the stored count, so a language switch only re-raises it.</summary>
    public string RebootInfoText => _rebootPendingCount == 0
        ? string.Empty
        : string.Format(Loc[_rebootPendingCount == 1 ? "RebootRequiredInfoOne" : "RebootRequiredInfo"], _rebootPendingCount);

    internal void ShowRebootNotice(int pendingCount)
    {
        _rebootPendingCount = pendingCount;
        OnPropertyChanged(nameof(RebootInfoText));
        RebootRequiredNotice = true;
    }

    [RelayCommand]
    private void DismissRebootNotice() => RebootRequiredNotice = false;

    /// <summary>The packages that asked for a restart in the batch that just finished; read by <see cref="ShowRebootDialogIfNeeded"/>.</summary>
    internal IReadOnlyList<string> RebootRequestedBy { get; private set; } = [];

    /// <summary>Test seam: replaces the two-button dialog and returns whether "restart now" was chosen. Null in production, where <see cref="ShowRebootDialog"/> goes through <see cref="Dialogs.Confirm"/>.</summary>
    internal Func<IReadOnlyList<string>, bool>? RebootDialogOverride { get; set; }

    /// <summary>Test seam for whether the main window is visible. A real <see cref="Window"/> against the shared test <see cref="Application"/> corrupts later tests' windows, so this is a plain probe.</summary>
    internal Func<bool>? MainWindowVisibleOverride { get; set; }

    /// <summary>Rows queued by an automatic update run, whose end message covers them; the generic end-of-run balloon leaves them out.</summary>
    private readonly HashSet<UpdateRowViewModel> _automaticRunRows = [];

    private bool IsMainWindowVisible() =>
        (MainWindowVisibleOverride ?? (() => Application.Current?.MainWindow?.IsVisible == true))();

    /// <summary>True when nobody can see the main window: hidden to the tray or minimised. The same probe as <see cref="IsMainWindowVisible"/> (so the test seam drives both), plus the minimised state.</summary>
    private bool IsMainWindowHiddenOrMinimized() =>
        MainWindowVisibleOverride is { } probe
            ? !probe()
            : Application.Current?.MainWindow is not { IsVisible: true, WindowState: not WindowState.Minimized };

    /// <summary>A run that ended while the window is hidden or minimised says so with one balloon: how many rows were updated and how many failed. Nothing for a stopped run that finished no row, and nothing while the window is up (it shows the rows itself). Called from <see cref="FinishRun"/> once the counts are final, before the after-run power action.</summary>
    internal void ReportRunFinished(IReadOnlyCollection<UpdateRowViewModel> batch)
    {
        // Rows an automatic run queued are reported by that run's own message; counting them here would say it twice.
        var reported = batch.Where(row => !_automaticRunRows.Remove(row)).ToList();
        var updated = reported.Count(r => r.InstallState == RowInstallState.Succeeded);
        var failed = reported.Count(r => r.InstallState == RowInstallState.Failed);
        if (updated + failed == 0)
        {
            _logging.Info($"Run-end notice skipped: no row finished ({batch.Count} in the run, {batch.Count - reported.Count} reported by an automatic run).");
            return;
        }

        if (!IsMainWindowHiddenOrMinimized())
        {
            _logging.Info($"Run-end notice skipped: the main window is visible ({updated} updated, {failed} failed).");
            return;
        }

        _logging.Info($"Run-end notice raised: {updated} updated, {failed} failed, the main window is hidden or minimised.");
        _notifications.NotifyRunFinished(updated, failed);
    }

    /// <summary>Once per batch or solo activity, called only from <see cref="ReportRebootsFor"/>, never mid-batch, and never onto a window nobody can see: hidden to tray gets the banner plus one balloon, with no reminder option and no automatic restart. Internal so a test can call it without driving a batch through a mock source that cannot report <c>RebootRequired</c>.</summary>
    internal void ShowRebootDialogIfNeeded(IReadOnlyList<string> names)
    {
        RebootRequestedBy = names;

        // The "when done" choice owns the restart question for this run: its countdown replaces the dialog.
        if (_afterRunOwnsReboot)
            return;

        if (!IsMainWindowVisible())
        {
            _notifications.NotifyRebootNeeded(names.Count);
            return;
        }

        var choice = RebootChoiceOverride?.Invoke(names)
            ?? (RebootDialogOverride is { } twoButton ? (twoButton(names) ? RebootChoice.Now : RebootChoice.Later) : ShowRebootDialog(names));
        ApplyRebootChoice(choice, names);
    }

    /// <summary>Restart now, remind in 1 hour or this evening; closing the dialog means no answer (no restart, no reminder).</summary>
    private RebootChoice ShowRebootDialog(IReadOnlyList<string> names)
    {
        var body = Loc["RebootDialogBody"] + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, names);
        return Dialogs.ConfirmThreeWay(
            Loc["RebootDialogTitle"], body, Loc["RebootDialogNow"], Loc["RebootRemindHour"], Loc["RebootRemindEvening"]) switch
        {
            ThreeWayChoice.Primary => RebootChoice.Now,
            ThreeWayChoice.Secondary => RebootChoice.RemindInHour,
            ThreeWayChoice.Tertiary => RebootChoice.RemindInEvening,
            _ => RebootChoice.Later,
        };
    }

    /// <summary>"Restart now" opens the countdown window first; the restart itself only follows its "go ahead". A cancel changes nothing here: the restart banner stays up as before. Fire and forget, the restart is imminent either way.</summary>
    private async Task RestartNowAsync(IReadOnlyList<string> names, Window? owner)
    {
        try
        {
            await PowerActionPrompt.RunAsync(PowerAction.Restart, string.Join(", ", names), owner);
        }
        catch (Exception ex)
        {
            _logging.Error("Failed to start a restart.", ex);
        }
    }
}

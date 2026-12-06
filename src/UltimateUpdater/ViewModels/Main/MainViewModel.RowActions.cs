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

// The per-row actions (IRowActions): the uninstall members and the shared lookups. Ignore and snooze,
/// failure tracking, downgrade and reinstall live in the MainViewModel.Row* files.
public partial class MainViewModel
{
    /// <summary>Package keys with an uninstall in flight. <see cref="InstallItemStatus"/> carries no action, so <see cref="TrackPersistentFailure"/> uses this to tell an uninstall's terminal status from an install's; otherwise three failed removals would flag the package NeedsManualWork and block its install, and a removal would clear a real install-failure streak. Populated only by <see cref="UninstallRowAsync"/>, for the span of its single-item <c>_installQueue.RunAsync</c> call.</summary>
    private readonly HashSet<string> _uninstallingKeys = new(StringComparer.Ordinal);

    /// <summary>Ignoring an update means "stop telling me about it", so it stops being counted too. A snoozed row is excluded the same way.</summary>
    private IEnumerable<UpdateRowViewModel> NotIgnored => Updates.Where(u => !IsIgnored(u.Item) && !IsSnoozed(u.Item));

    // A row's sub-list (Steam's games) collapses like a category group and is remembered the same way: the row is rebuilt whenever a scan streams in results, so the state cannot live on it.
    bool IRowActions.IsSubListExpanded(string key) => IsGroupExpanded(key);

    void IRowActions.SetSubListExpanded(string key, bool expanded) => SetGroupExpanded(key, expanded);

    private Services.Sources.IUpdateSource? SourceFor(UpdateItem item) =>
        _sources.FirstOrDefault(s => s.Id == item.SourceId);

    /// <summary>Test seam (null in production): answers the uninstall confirmation, which the headless dialog layer would decline.</summary>
    internal Func<bool>? UninstallConfirmOverride { get; set; }

    /// <summary>Removing a package is destructive, so it is confirmed first and then runs through the same queue and progress window as an install: one item, action Uninstall. Admin sources use the elevated worker (one UAC prompt), user-scope ones run in-process. With nothing else running it owns the shared install state like any solo activity; while a batch or another activity runs it is a side run: its own concurrent queue run and token, the row appended to the progress list, no flags touched. An admin uninstall then waits for the elevated worker's exclusive slot and shows as queued. Only a row that is already queued or running is refused.</summary>
    internal async Task UninstallRowAsync(UpdateRowViewModel row)
    {
        // A scan or a running install batch does not matter: removing something is independent of looking for updates and the queue takes concurrent runs. Only this row's own work blocks it.
        if (UninstallBlockedForRow(row))
        {
            Dialogs.Warn(Loc["UninstallBlockedByActivity"]);
            return;
        }

        // A row whose source has no removal of its own goes through the uninstaller (MainViewModel.RowUninstall.cs).
        if (UsesMappedUninstall(row.Item))
        {
            await UninstallMappedRowAsync(row);
            return;
        }

        var confirmed = UninstallConfirmOverride?.Invoke() ?? Dialogs.Confirm(
            string.Format(Loc["UninstallConfirmHeadline"], row.Name),
            Loc["UninstallConfirmBody"],
            confirmText: Loc["UninstallButton"],
            destructive: true);
        if (!confirmed)
            return;

        // Dialogs.Confirm pumps messages: an interactive retry's non-modal window (ErrorDetailWindow, via ShowOwned) can finish and hand off to a fresh loop meanwhile, or the row can be queued. Re-check, or the row would run twice at once.
        if (UninstallBlockedForRow(row))
        {
            Dialogs.Warn(Loc["UninstallBlockedByActivity"]);
            return;
        }

        if (RefusedWhileSelfUpdateApplies("Uninstall"))
            return;

        await RunSingleRowActionAsync(row, InstallAction.Uninstall);
    }

    /// <summary>The run itself, after the caller confirmed and checked its gates: one row through the install queue as <paramref name="action"/> (Uninstall or FreshInstall), as a side run when another activity is going. The row's state carries the outcome. Shared so the reinstall flow can confirm once and still use the same paths as the single actions.</summary>
    private async Task RunSingleRowActionAsync(UpdateRowViewModel row, InstallAction action, UpdateItem? runItem = null)
    {
        var uninstall = action == InstallAction.Uninstall;
        var (token, sideCts) = BeginUninstallActivity(row, uninstall);

        var key = PackageKey(row.Item);
        if (uninstall)
            _uninstallingKeys.Add(key);

        try
        {
            await _installQueue.RunAsync([runItem ?? row.Item], token, action);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // A user-triggered handler, like RetryInteractiveAsync: whatever the source throws must end this row's uninstall, never the app. Logging alone would leave the row showing BeginInstall's running state for ever. _installQueue.RunAsync normally reports failure through ReportInstallStatus, but an exception that escapes it never reaches the row unless this catch tells it.
            _logging.Error($"{action} failed", ex);
            // InstallQueue.RunAsync's own finally or FailRemaining usually already gave the row a terminal status. Fall back to Idle only if nothing did, or a correct result would be overwritten.
            if (row.InstallState is RowInstallState.Queued or RowInstallState.Running)
                row.MarkNotInstalled(Loc[uninstall ? "UninstallFailed" : "InstallFailed"]);
        }
        finally
        {
            if (uninstall)
                _uninstallingKeys.Remove(key);
            EndUninstallActivity(row, sideCts);
        }
    }

    /// <summary>Joins the shared install machinery for one row run. While another activity owns it, the run is a side run (its own token, counted in <see cref="_sideUninstalls"/>, the row added to the batch); otherwise it takes the machinery over as a solo activity. Either way <see cref="_installActivityRunning"/> stays true until <see cref="EndUninstallActivity"/>, so a reboot dialog of another activity waits and "Restart now" cannot cut this run off. <paramref name="removed"/> makes the finished row read "Uninstalled" in red rather than a green "done".</summary>
    private (CancellationToken Token, CancellationTokenSource? SideCts) BeginUninstallActivity(UpdateRowViewModel row, bool removed)
    {
        if (!_installActivityRunning)
            return (BeginSoloActivity(row, r => r.WasUninstalled = removed), null);

        var sideCts = new CancellationTokenSource();
        _sideUninstallCts.Add(sideCts);
        _sideUninstalls++;

        if (!InstallBatch.Contains(row))
            InstallBatch.Add(row);
        row.BeginInstall();
        row.IsSelected = false;
        row.WasUninstalled = removed;
        RefreshInstallProgress();
        return (sideCts.Token, sideCts);
    }

    /// <summary>The finish of <see cref="BeginUninstallActivity"/>: a side run releases its share and reports a needed reboot, a solo run ends the activity (<see cref="EndSoloActivity"/>).</summary>
    private void EndUninstallActivity(UpdateRowViewModel row, CancellationTokenSource? sideCts)
    {
        if (sideCts is not null)
        {
            EndSideUninstall(sideCts);
            ReportRebootsFor([row]);
        }
        else
        {
            EndSoloActivity(row);
        }
    }

    /// <summary>The lane (package manager) an interactive retry is using. The retry runs outside the install queue, so a side uninstall in the same lane would run beside it and hit the manager's single-operation lock.</summary>
    private string? _interactiveRetryLane;

    /// <summary>The cases an uninstall is refused: this row is already queued or running (batch install, another uninstall, interactive retry), or an interactive retry holds its manager.</summary>
    internal bool UninstallBlockedForRow(UpdateRowViewModel row) =>
        _reinstallingKeys.Contains(PackageKey(row.Item)) || RowBusyForUninstall(row);

    /// <summary>The row's own activity, without a reinstall's hold: what a running reinstall re-checks after each wait.</summary>
    private bool RowBusyForUninstall(UpdateRowViewModel row) =>
        row.InstallState is RowInstallState.Queued or RowInstallState.Running
        || row.IsRunningInteractively
        || (_interactiveRetryLane is { } lane
            && string.Equals(lane, InstallQueue.LaneKey(row.Item), StringComparison.OrdinalIgnoreCase))
        || _uninstallingKeys.Contains(PackageKey(row.Item))
        || _installPending.Contains(row);
}

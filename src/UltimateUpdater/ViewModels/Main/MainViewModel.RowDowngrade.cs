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

// Downgrade and the interactive retry of a row, both run as a solo activity.
public partial class MainViewModel
{
    /// <summary>Takes over the shared install state for one solo run (downgrade, interactive retry, uninstall without a running batch): renews the token, flags the activity, puts the row into its running state and starts the progress. <paramref name="prepareRow"/> runs after the row is deselected and before the progress starts, for what only that run sets on its row.</summary>
    private CancellationToken BeginSoloActivity(UpdateRowViewModel row, Action<UpdateRowViewModel>? prepareRow = null)
    {
        _installCts?.Cancel();
        _installCts?.Dispose();
        _installCts = new CancellationTokenSource();
        var token = _installCts.Token;
        _installActivityRunning = true;
        IsInstalling = true;

        row.BeginInstall();
        row.IsSelected = false;
        prepareRow?.Invoke(row);
        StartInstallProgress([row]);
        return token;
    }

    /// <summary>The finish of <see cref="BeginSoloActivity"/>: releases the shared state, reports a needed reboot and hands the queue back to anything that waited.</summary>
    private void EndSoloActivity(UpdateRowViewModel row)
    {
        var released = EndInstallActivity();
        ReportRebootsFor([row]);
        if (released)
            HandOffPendingInstalls();
    }

    /// <summary>Takes back a row built only for a downgrade that never started, so a declined or refused downgrade leaves no ghost entry.</summary>
    private void RemoveUnusedTransientRow(UpdateRowViewModel row)
    {
        var key = PackageKey(row.Item);
        if (_rowsByKey.TryGetValue(key, out var held) && ReferenceEquals(held, row))
            _rowsByKey.Remove(key);

        Updates.Remove(row);
    }

    /// <summary>A row for a package the table has no reason to show (fully up to date), built only so the History window's downgrade button has something to run and report progress on. Tracked in <see cref="_rowsByKey"/> and <see cref="Updates"/> so the next scan reconciles or removes it like a finished row.</summary>
    internal UpdateRowViewModel CreateTransientRow(string sourceId, string itemId, string name, string? installedVersion)
    {
        var item = new UpdateItem
        {
            Id = itemId,
            SourceId = sourceId,
            // The row sits under its source's own group for the run, not under "Software" whatever it is.
            Category = _sources.FirstOrDefault(s => s.Id == sourceId)?.Category ?? UpdateCategory.Software,
            Name = name,
            InstalledVersion = installedVersion,
        };

        var row = new UpdateRowViewModel(item, _logging, Ignore, this, ShowErrorDetail, ShowChangelogAsync);
        TrackSelection(row);
        _rowsByKey[PackageKey(item)] = row;
        Updates.Add(row);
        ResolveIconsAsync([row]);
        return row;
    }

    /// <summary>"Back to {version}". Confirmed first, with a warning that the newer version will be offered again on the next scan, then run like an uninstall (one item, the shared elevation, progress and history plumbing) with the target item's <see cref="UpdateItem.AvailableVersion"/> and <see cref="UpdateItem.PinnedVersion"/> pinned to the older version by <see cref="UpdateItem.WithPinnedVersion"/>. A solo activity like uninstall and interactive retry (see <see cref="_installActivityRunning"/>): it owns the shared progress and elevation state and cannot run beside a batch or another solo activity.</summary>
    private async Task DowngradeAsync(UpdateRowViewModel row, string targetVersion, bool removeRowIfNotStarted = false)
    {
        if (!DowngradeMayStart(row, targetVersion))
        {
            if (removeRowIfNotStarted)
                RemoveUnusedTransientRow(row);
            return;
        }

        var token = BeginSoloActivity(row, r => r.LastDowngradeTarget = targetVersion);
        var pinnedItem = row.Item.WithPinnedVersion(targetVersion);

        try
        {
            await _installQueue.RunAsync([pinnedItem], token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // A user-triggered handler: whatever the source throws must end this row's run, never the app.
            _logging.Error("Downgrade failed", ex);
            if (row.InstallState is RowInstallState.Queued or RowInstallState.Running)
                row.MarkNotInstalled(Loc["InstallFailed"]);
        }
        finally
        {
            EndSoloActivity(row);
        }
    }

    /// <summary>The gates in front of a downgrade: no other activity running (before and after the confirmation, which pumps messages), the user's confirmation, and no pending self-update.</summary>
    private bool DowngradeMayStart(UpdateRowViewModel row, string targetVersion)
    {
        if (_installActivityRunning)
        {
            Dialogs.Warn(Loc["DowngradeBlockedByActivity"]);
            return false;
        }

        // A plain hyphen for a row with no known installed version, kept out of the dialog's argument list so the hardwired-text scan does not take it for an untranslated word (HardwiredTextTests.cs).
        var installedVersionText = row.Item.InstalledVersion ?? "-";
        var confirmBody = string.Format(Loc["DowngradeConfirmBody"], row.Name, installedVersionText, targetVersion);
        var confirmText = string.Format(Loc["RowDowngrade"], targetVersion);
        var confirmed = Dialogs.Confirm(
            Loc["DowngradeConfirmTitle"], confirmBody, confirmText: confirmText, destructive: true);
        if (!confirmed)
            return false;

        // Dialogs.Confirm pumps messages; re-check as UninstallRowAsync does after its confirmation.
        if (_installActivityRunning)
        {
            Dialogs.Warn(Loc["DowngradeBlockedByActivity"]);
            return false;
        }

        return !RefusedWhileSelfUpdateApplies("Rollback");
    }

    // The per-row "Install" button queues just that row.
    void IRowActions.InstallSingle(UpdateRowViewModel row) => _ = Background.Run(EnqueueInstallAsync([row]), _logging, "install single");

    // The per-row "stop this one" button; the rest of the queue keeps running.
    void IRowActions.CancelSingle(UpdateRowViewModel row)
    {
        if (!CancelMappedUninstall(row))
            _installQueue.CancelItem(row.Item.SourceId, row.Item.Id);
    }

    // The Start and Uninstall entries on a row's context menu.

    bool IRowActions.CanStart(UpdateItem item) => SourceFor(item)?.LaunchTarget(item) is not null;

    bool IRowActions.CanUninstall(UpdateItem item) => SourceFor(item)?.CanUninstall(item) ?? false;

    void IRowActions.Start(UpdateRowViewModel row)
    {
        // The source's own target first (a launcher URI, a Steam game); otherwise the executable resolved from the uninstall registry, which gives an ordinary package a Start at all.
        var target = SourceFor(row.Item)?.LaunchTarget(row.Item) ?? row.LaunchTargetPath;
        if (string.IsNullOrEmpty(target))
            return;

        // A Store app has no exe to run; its application id is started through explorer, and nothing else starting with "shell:" gets that far (the URI launcher refuses the scheme).
        if (PackagedAppLauncher.IsPackagedAppTarget(target))
            PackagedAppLauncher.LaunchDetached(target, _logging);
        else
            UriLauncher.LaunchDetached(target, _logging);
    }

    void IRowActions.Uninstall(UpdateRowViewModel row) => _ = Background.Run(UninstallRowAsync(row), _logging, "uninstall");

    void IRowActions.RetryInteractive(UpdateRowViewModel row) => _ = Background.Run(RetryInteractiveAsync(row), _logging, "retry interactive");

    /// <summary>Test seam, set only by the tests: replaces the call to <see cref="WingetSource.InstallInteractiveAsync"/> so a test can hold the interactive retry "running". The gate in <see cref="RetryInteractiveAsync"/> (the row must resolve to a real <see cref="WingetSource"/>) stays.</summary>
    internal Func<UpdateItem, IProgress<Models.InstallProgress>, CancellationToken, Task>? RetryInteractiveOverride { get; set; }

    /// <summary>The one narrow exception to "never --interactive", with every boundary enforced here rather than by the UI hiding the entry:
    /// 1. reachable only from a click on this row's context menu (<see cref="ShowRetryInteractiveButton"/> is never read by a batch or automatic path);
    /// 2. refuses when <see cref="App.IsUnattended"/>;
    /// 3. never goes through the elevated worker: it calls <see cref="WingetSource.InstallInteractiveAsync"/> in-process, bypassing <see cref="InstallQueue"/> and <see cref="InstallQueue.NeedsElevation"/>. A per-machine install needing administrator rights is winget's own concern (it can raise its own UAC prompt) and may not succeed from here, an accepted trade-off for a last-resort retry;
    /// 4. exactly one attempt: no loop, no re-arming; the row returns to the normal Failed or Succeeded path.</summary>
    internal async Task RetryInteractiveAsync(UpdateRowViewModel row)
    {
        if (App.IsUnattended || !row.ShowRetryInteractiveButton)
            return;

        // The user clicked this on purpose, so a refusal says why (the uninstall path does the same).
        if (_installActivityRunning)
        {
            Dialogs.Warn(Loc["RetryBlockedByActivity"]);
            return;
        }

        if (SourceFor(row.Item) is not WingetSource source)
            return;

        if (RefusedWhileSelfUpdateApplies("Interactive retry"))
            return;

        _interactiveRetryLane = InstallQueue.LaneKey(row.Item);
        var token = BeginSoloActivity(row, r => r.IsRunningInteractively = true);

        var progress = new Progress<Models.InstallProgress>(p => row.ApplyInstallStatus(
            new InstallItemStatus(row.SourceId, row.Item.Id, p.PercentComplete, Loc["RowRunningInteractive"], null, null)
            {
                RebootRequired = p.RebootRequired,
            }));

        var started = System.Diagnostics.Stopwatch.StartNew();
        _logging.Event(ActivityLog.Install, ActivityLog.InstallStarted(row.Item, InstallAction.Install, elevated: false));

        try
        {
            if (RetryInteractiveOverride is not null)
                await RetryInteractiveOverride(row.Item, progress, token);
            else
                await source.InstallInteractiveAsync(row.Item, progress, token);

            _logging.Event(ActivityLog.Install, ActivityLog.InstallSucceeded(row.Item, InstallAction.Install, started.Elapsed));
            row.ApplyInstallStatus(new InstallItemStatus(row.SourceId, row.Item.Id, 100, null, true, null));
            AppendInteractiveRetryHistory(row, success: true, error: null);
            // This path bypasses ReportInstallStatus (Install.cs), the batch loop's status dispatch: an interactive retry runs standalone on the source. Every other terminal status calls this from there, so this entry point must call it itself.
            TrackPersistentFailure(row);
        }
        catch (OperationCanceledException)
        {
            row.MarkNotInstalled(Loc["InstallCancelled"]);
        }
        catch (Exception ex)
        {
            // A user-triggered handler: winget's exception surface is unbounded (it runs out of process through the CLI or module) and must end in a failed row, never an unhandled dispatcher exception.
            _logging.EventFailed(ActivityLog.Install, ActivityLog.InstallFailed(row.Item, InstallAction.Install, started.Elapsed, ex.Message));
            _logging.Error("Interactive retry failed", ex);
            var message = Loc["InstallFailed"];
            row.ApplyInstallStatus(new InstallItemStatus(row.SourceId, row.Item.Id, 0, null, false, message) { Detail = ex.Message });
            AppendInteractiveRetryHistory(row, success: false, error: message, detail: ex.Message);
            TrackPersistentFailure(row);
        }
        finally
        {
            row.IsRunningInteractively = false;
            _interactiveRetryLane = null;
            EndSoloActivity(row);
        }
    }

    private void AppendInteractiveRetryHistory(UpdateRowViewModel row, bool success, string? error, string? detail = null) =>
        _history.Append(HistoryEntry.ForItem(row.Item, InstallAction.Install, success, error, detail: detail));
}

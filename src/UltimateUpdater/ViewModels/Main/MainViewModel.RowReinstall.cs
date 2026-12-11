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

// Reinstall of a row: remove it, then install it fresh.
public partial class MainViewModel
{
    /// <summary>Test seam (null in production): answers the reinstall confirmation.</summary>
    internal Func<bool>? ReinstallConfirmOverride { get; set; }

    /// <summary>Packages whose reinstall is between its confirmation and its end. Their row is the only way back to the program once the old version is gone, so a scan neither drops nor replaces it (<see cref="HeldByReinstall"/>).</summary>
    private readonly HashSet<string> _reinstallingKeys = new(StringComparer.Ordinal);

    /// <summary>A row a scan must leave alone: a reinstall is running on it, or its old version is removed and only the install is left (the row carries that install's retry).</summary>
    private bool HeldByReinstall(UpdateRowViewModel row) =>
        row.PendingFreshInstall || _reinstallingKeys.Contains(PackageKey(row.Item));

    void IRowActions.Reinstall(UpdateRowViewModel row) => _ = Background.Run(ReinstallRowAsync(row), _logging, "reinstall");

    void IRowActions.RetryFreshInstall(UpdateRowViewModel row) => _ = Background.Run(RetryFreshInstallAsync(row), _logging, "retry fresh install");

    /// <summary>Removes the old version and installs the new one, for winget's different-install-technology refusal. Each step runs only after the one before succeeded:
    /// 1. the source must be able to fetch the new version (<see cref="IFreshInstallSource.CanFetchAsync"/>), else nothing is touched;
    /// 2. the user confirms once, with the package named;
    /// 3. the removal runs through the row's own uninstall path;
    /// 4. the fresh install (<see cref="InstallAction.FreshInstall"/>) runs through the same queue into the scope the program had (read before the removal; unknown means no scope named), so a user-scope package is reinstalled in this process and a machine-wide one machine-wide.
    /// A failure of step 3 flags the row <see cref="UpdateRowViewModel.ReinstallRemovalFailed"/>, so its retry runs the whole flow again. A failure of step 4 flags it <see cref="UpdateRowViewModel.PendingFreshInstall"/>, so its retry repeats step 4 only (<see cref="RetryFreshInstallAsync"/>).</summary>
    internal async Task ReinstallRowAsync(UpdateRowViewModel row)
    {
        // Every gate is enforced here, not only by hiding the menu entry.
        if (!(row.ShowReinstallButton || row.ReinstallRemovalFailed) || SourceFor(row.Item) is not IFreshInstallSource source)
            return;

        if (UninstallBlockedForRow(row))
        {
            Dialogs.Warn(Loc["ReinstallBlockedByActivity"]);
            return;
        }

        // Held from here, before the first await: the lookup, the confirm dialog and the scope read all leave the row looking Failed, so a second reinstall, an uninstall or a Retry would pass its own gate and work on the same package.
        var key = PackageKey(row.Item);
        _reinstallingKeys.Add(key);
        try
        {
            await ReinstallHeldRowAsync(row, source);
        }
        finally
        {
            _reinstallingKeys.Remove(key);
        }
    }

    private async Task ReinstallHeldRowAsync(UpdateRowViewModel row, IFreshInstallSource source)
    {
        if (!await CanFetchFreshAsync(row.Item, source))
            return;

        var confirmed = ReinstallConfirmOverride?.Invoke() ?? Dialogs.Confirm(
            string.Format(Loc["ReinstallConfirmTitle"], row.Name),
            string.Format(Loc["ReinstallConfirmBody"], row.Name),
            confirmText: Loc["TryAgainReinstall"],
            destructive: true);
        if (!confirmed)
        {
            _logging.Info($"Reinstall of '{row.Item.Id}': declined; nothing was changed.");
            return;
        }

        // The confirm dialog pumps messages: the row can have been queued or changed meanwhile. This reinstall's own hold is not "activity" (UninstallBlockedForRow would refuse it).
        if (ReinstallRowGone(row))
        {
            Dialogs.Warn(Loc["ReinstallBlockedByActivity"]);
            return;
        }

        if (RefusedWhileSelfUpdateApplies("Reinstall"))
            return;

        // Before the removal: afterwards there is nothing to read the scope from.
        var scope = await ReadInstalledScopeAsync(row, source);

        // The scope read takes seconds with the row still Failed: a Retry clicked meanwhile has queued it.
        if (ReinstallRowGone(row))
        {
            Dialogs.Warn(Loc["ReinstallBlockedByActivity"]);
            return;
        }

        row.PendingFreshInstallScope = scope;
        _logging.Info($"Reinstall of '{row.Item.Id}': removing the old version.");
        await RunSingleRowActionAsync(row, InstallAction.Uninstall);
        if (row.InstallState != RowInstallState.Succeeded)
        {
            // The row carries the failed removal; its Retry reruns the whole reinstall, since a bare removal that succeeded would leave the program gone with nothing installed.
            row.ReinstallRemovalFailed = true;
            _logging.Warn($"Reinstall of '{row.Item.Id}': the removal did not finish; the new version was not installed.");
            return;
        }

        row.PendingFreshInstall = true;
        await RunFreshInstallAsync(row);
    }

    /// <summary>The first step of every fresh install: the source must be able to fetch the package right now (<see cref="IFreshInstallSource.CanFetchAsync"/>). A lookup that says no or fails tells the user once and ends the flow with nothing changed.</summary>
    private async Task<bool> CanFetchFreshAsync(UpdateItem item, IFreshInstallSource source)
    {
        _logging.Info($"Reinstall of '{item.Id}': checking that the new version can be fetched.");
        bool fetchable;
        try
        {
            fetchable = await source.CanFetchAsync(item, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logging.Warn($"Reinstall of '{item.Id}': the lookup failed: {ex.Message}");
            fetchable = false;
        }

        if (!fetchable)
        {
            _logging.Warn($"Reinstall of '{item.Id}': the new version cannot be fetched; nothing was changed.");
            Dialogs.Warn(Loc["ReinstallUnavailable"]);
        }

        return fetchable;
    }

    /// <summary>"Reinstall" on a history entry of an uninstalled program: the removal already happened, so this is the install half of the reinstall order only. The same steps in the same order as <see cref="ReinstallHeldRowAsync"/>: lookup (<see cref="CanFetchFreshAsync"/>), ONE confirmation, then <see cref="InstallAction.FreshInstall"/> through <see cref="RunFreshInstallAsync"/> (the shared guard and elevation routing; no scope is named, there is nothing left to read it from). Refused unattended; the program's winget id is re-validated here, whatever the history file holds.</summary>
    internal async Task ReinstallFromHistoryAsync(HistoryEntry entry)
    {
        if (App.IsUnattended || entry is not { Action: "uninstall", Success: true }
            || HistoryEntry.SafeWingetId(entry.WingetId) is not { } wingetId)
            return;

        var item = new UpdateItem { Id = wingetId, SourceId = "winget", Name = entry.Name, Category = UpdateCategory.Software };
        if (SourceFor(item) is not IFreshInstallSource source)
            return;

        // A reuse of a live row for the same package, never a second row with the same key racing it for status reports (INVARIANTS "Install status is keyed by source AND item id").
        var existing = FindRow(item.SourceId, item.Id);
        var key = PackageKey(item);
        if (_reinstallingKeys.Contains(key) || (existing is not null && UninstallBlockedForRow(existing)))
        {
            Dialogs.Warn(Loc["ReinstallBlockedByActivity"]);
            return;
        }

        // Held from before the first await, like ReinstallRowAsync: the lookup and the confirm dialog both pump messages.
        _reinstallingKeys.Add(key);
        try
        {
            // The history file is user-writable: the id that will really be installed goes to the log before the lookup and into the confirm text.
            _logging.Info($"Reinstall from history: '{entry.Name}' as winget id '{wingetId}'.");
            if (!await CanFetchFreshAsync(item, source))
                return;

            var confirmed = ReinstallConfirmOverride?.Invoke() ?? Dialogs.Confirm(
                Loc["HistoryReinstall"],
                HistoryReinstallConfirmText(entry.Name, wingetId),
                confirmText: Loc["HistoryReinstall"]);
            if (!confirmed)
            {
                _logging.Info($"Reinstall of '{item.Id}': declined; nothing was changed.");
                return;
            }

            if ((existing is not null && RowBusyForUninstall(existing)) || RefusedWhileSelfUpdateApplies("Reinstall"))
                return;

            // The row exists only once the install really starts, so a declined or failed lookup leaves no ghost entry in the table.
            var row = existing ?? CreateTransientRow(item.SourceId, item.Id, entry.Name, null);
            await RunFreshInstallAsync(row);
        }
        finally
        {
            _reinstallingKeys.Remove(key);
        }
    }

    /// <summary>The history reinstall's confirm text: the name from the history line and the winget id that is really installed.</summary>
    internal string HistoryReinstallConfirmText(string name, string wingetId) =>
        string.Format(Loc["HistoryReinstallConfirm"], $"{name} ({wingetId})");

    /// <summary>The reinstall's post-wait gate: the row no longer offers it, or other work took the row.</summary>
    private bool ReinstallRowGone(UpdateRowViewModel row) =>
        !(row.ShowReinstallButton || row.ReinstallRemovalFailed) || RowBusyForUninstall(row);

    private async Task<string?> ReadInstalledScopeAsync(UpdateRowViewModel row, IFreshInstallSource source)
    {
        string? scope;
        try
        {
            scope = InstallScopes.Normalize(await source.GetInstalledScopeAsync(row.Item, CancellationToken.None));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logging.Warn($"Reinstall of '{row.Item.Id}': the install scope could not be read: {ex.Message}");
            scope = null;
        }

        _logging.Info($"Reinstall of '{row.Item.Id}': installed scope {scope ?? "unknown (none will be named)"}.");
        return scope;
    }

    /// <summary>The row's retry after a reinstall already removed the old version: the install alone.</summary>
    internal async Task RetryFreshInstallAsync(UpdateRowViewModel row)
    {
        if (!row.PendingFreshInstall || SourceFor(row.Item) is not IFreshInstallSource)
            return;

        if (UninstallBlockedForRow(row))
        {
            Dialogs.Warn(Loc["ReinstallBlockedByActivity"]);
            return;
        }

        if (RefusedWhileSelfUpdateApplies("Reinstall"))
            return;

        await RunFreshInstallAsync(row);
    }

    private async Task RunFreshInstallAsync(UpdateRowViewModel row)
    {
        _logging.Info($"Reinstall of '{row.Item.Id}': installing the new version.");
        await RunSingleRowActionAsync(row, InstallAction.FreshInstall, row.Item.WithInstallScope(row.PendingFreshInstallScope));

        if (row.InstallState == RowInstallState.Succeeded)
        {
            row.PendingFreshInstall = false;
            _logging.Info($"Reinstall of '{row.Item.Id}': done.");
        }
        else
        {
            _logging.Warn($"Reinstall of '{row.Item.Id}': the new version did not install; a retry repeats the install only.");
        }
    }
}

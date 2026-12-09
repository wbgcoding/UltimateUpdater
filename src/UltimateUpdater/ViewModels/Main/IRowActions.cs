using UltimateUpdater.Models;

namespace UltimateUpdater.ViewModels.Main;

/// <summary>
/// The row-level actions that need the app's sources and install queue (Start and Uninstall) handed
/// to the row so its context menu can offer them without the row itself knowing how they work. The
/// main view model implements it; a row built without one (tests) simply offers neither.
/// </summary>
public interface IRowActions
{
    bool CanStart(UpdateItem item);

    bool CanUninstall(UpdateItem item);

    void Start(UpdateRowViewModel row);

    void Uninstall(UpdateRowViewModel row);

    /// <summary>True when the row's source has no removal of its own but the row maps to exactly one installed
    /// program the uninstaller can remove. False until <see cref="LoadUninstallMapping"/> has read the installed programs.</summary>
    bool CanUninstallMapped(UpdateRowViewModel row) => false;

    /// <summary>Reads the installed programs (once per scan) for a row that could map to one, then tells the row to
    /// ask again. Called when the row's context menu opens; does nothing for any other row.</summary>
    void LoadUninstallMapping(UpdateRowViewModel row)
    {
    }

    /// <summary>What installing this row runs (command or sentence), asked of its source when the hover text opens; null when the source says nothing.</summary>
    InstallDescription? DescribeInstall(UpdateItem item) => null;

    /// <summary>Queues just this one row for installation (joining any batch already running).</summary>
    void InstallSingle(UpdateRowViewModel row)
    {
    }

    /// <summary>Stops just this one row while it is running; the rest of the queue, and the rest
    /// of an admin batch it might be part of, keeps going.</summary>
    void CancelSingle(UpdateRowViewModel row)
    {
    }

    /// <summary>The narrow exception to "never --interactive", reachable only from the row's own gated
    /// command, which re-checks the same gates itself.</summary>
    void RetryInteractive(UpdateRowViewModel row)
    {
    }

    /// <summary>"Reinstall" for winget's different-install-technology refusal: checks the new version can be
    /// fetched, confirms, removes the old version and installs the new one. Reachable only when
    /// <see cref="UpdateRowViewModel.ShowReinstallButton"/> is true, which the handler re-checks.</summary>
    void Reinstall(UpdateRowViewModel row)
    {
    }

    /// <summary>The retry after a reinstall removed the old version but the install failed: repeats only the
    /// install, never the removal.</summary>
    void RetryFreshInstall(UpdateRowViewModel row)
    {
    }

    /// <summary>Adds the row's package to, or removes it from, the list ticked after every search.</summary>
    void ToggleAlwaysSelect(UpdateRowViewModel row)
    {
    }

    /// <summary>True while the package is on the list the automatic update run is limited to.</summary>
    bool IsAutoUpdateListed(UpdateRowViewModel row) => false;

    /// <summary>True while the package is excluded from the automatic update run.</summary>
    bool IsAutoUpdateNever(UpdateRowViewModel row) => false;

    /// <summary>True while the automatic update run only touches the packages on its list.</summary>
    bool AutoUpdateLimitedToList => false;

    /// <summary>Adds the row's package to, or removes it from, the list the automatic update run is limited to.</summary>
    void ToggleAutoUpdateListed(UpdateRowViewModel row)
    {
    }

    /// <summary>Adds the row's package to, or removes it from, the packages the automatic update run never touches.</summary>
    void ToggleAutoUpdateNever(UpdateRowViewModel row)
    {
    }

    /// <summary>Ignores every version of this one package (not just the current one).</summary>
    void IgnoreAllVersions(UpdateRowViewModel row)
    {
    }

    /// <summary>Opens the ignore list window (the row menu's "Manage ignored updates").</summary>
    void ShowIgnoreList()
    {
    }

    /// <summary>"Remind me later" for the given duration ("day"/"week"/"month"). Clears any Ignore on
    /// the same row, the two are mutually exclusive.</summary>
    void Snooze(UpdateRowViewModel row, string duration)
    {
    }

    /// <summary>Clears a snooze early: the "show again now" entry on an already-snoozed row.</summary>
    void Unsnooze(UpdateRowViewModel row)
    {
    }

    /// <summary>"Try normally again": clears the persisted failure tally and the row's own
    /// <see cref="RowInstallState.NeedsManualWork"/> flag, back to plain Idle.</summary>
    void ResetPersistentFailure(UpdateRowViewModel row)
    {
    }

    /// <summary>"Back to the previous version": confirms first, then runs the pinned install
    /// through the exact same path as any other install (elevation, restore point, history entry).
    /// Reachable only when <see cref="UpdateRowViewModel.ShowDowngradeButton"/> is true.</summary>
    void Downgrade(UpdateRowViewModel row)
    {
    }

    /// <summary>Retry of a failed rollback: the same pinned version again, never a plain upgrade.</summary>
    void RetryDowngrade(UpdateRowViewModel row, string targetVersion)
    {
    }

    /// <summary>
    /// Whether a row's own collapsible sub-list is open. Kept by the main view model rather than the
    /// row, so it survives the table being rebuilt mid-scan. Default (no actions wired, e.g. in tests):
    /// open.
    /// </summary>
    bool IsSubListExpanded(string key) => true;

    void SetSubListExpanded(string key, bool expanded)
    {
    }
}

using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Support;
using UltimateUpdater.ViewModels.Automation;

namespace UltimateUpdater.ViewModels.Main;

// The automatic update run: scan, pick what the user's settings allow, then ask first or install, and say what happened.
public partial class MainViewModel
{
    /// <summary>How long a click on the run's balloon still selects the rows it spoke about.</summary>
    private static readonly TimeSpan BalloonSelectionLife = TimeSpan.FromMinutes(30);

    /// <summary>How often a running automatic batch is looked at; a test shortens it.</summary>
    internal TimeSpan AutoUpdatePollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The ask-first window of the run; a test replaces its window through <see cref="AutomationPromptService.ShowOverride"/>.</summary>
    internal AutomationPromptService AutomationPrompts { get; set; } = new();

    /// <summary>Test seam: who wakes scheduled runs on this machine. Null reads the real answer.</summary>
    internal Func<BackgroundRoute>? AutomaticRouteOverride { get; set; }

    /// <summary>Takes the admin rows an automatic run could not run; null opens the "admin parts skipped" window. A test replaces it.</summary>
    internal Func<IReadOnlyList<UpdateRowViewModel>, Task>? AdminSkippedHandler { get; set; }

    /// <summary>"Open app" of the prompt: the host shows the main window.</summary>
    public event Action? OpenAppRequested;

    private (IReadOnlyList<string> Keys, string Message, DateTimeOffset At)? _balloonSelection;

    private BackgroundRoute AutomaticRoute() =>
        AutomaticRouteOverride?.Invoke() ?? ServiceAvailability.Current(_settings.Current.Automation).Route;

    /// <summary>
    /// The scheduled "update" job. Returns false when it stepped aside (a scan or an install is busy) and stays due.
    /// A scan that did not end cleanly installs nothing, since its rows may be stale.
    /// </summary>
    internal async Task<bool> RunAutoUpdateAsync(CancellationToken cancellationToken)
    {
        var settings = _settings.Current.Automation.Update;
        if (!settings.Enabled)
            return true;

        using var background = BackgroundScope.Enter();

        // The scan also records the "scan" run, so the plain scan job does not repeat it right after.
        var scan = await RunBackgroundScanAsync(announce: false);
        if (scan is null)
            return false;

        if (scan is false)
        {
            _logging.Info("Automatic update run: the scan did not finish cleanly, nothing was installed.");
            return true;
        }

        var (selection, rows) = await SelectAutomaticUpdatesAsync(settings);
        _logging.Info(
            $"Automatic update run ({settings.Mode}): {selection.Install.Count} to install, {selection.AdminRows.Count} need admin rights, "
            + $"{selection.SkippedRunning.Count} skipped because running, {selection.SkippedOther.Count} left out.");

        if (selection.Install.Count + selection.AdminRows.Count == 0 && selection.SkippedRunning.Count == 0)
            return true;

        if (settings.Mode == AutomationMode.Ask)
            await AskAboutUpdatesAsync(selection, rows, cancellationToken);
        else
            await InstallAutomaticallyAsync(selection, rows, cancellationToken);

        return true;
    }

    /// <summary>The filter's verdict over the visible rows, plus the rows by key. The running-program probe is the install path's own, once for the whole batch and off the UI thread.</summary>
    private async Task<(AutoUpdateSelection Selection, Dictionary<string, UpdateRowViewModel> Rows)> SelectAutomaticUpdatesAsync(AutoUpdateSettings settings)
    {
        // A version still held back is never offered, the same as the table's headline.
        var visible = VisibleUpdates(row => !row.IsHeldBack);
        var snapshot = await Task.Run(_installBlockers.CaptureBatchSnapshot);

        var rows = new Dictionary<string, UpdateRowViewModel>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<AutoUpdateCandidate>(visible.Count);
        foreach (var row in visible)
        {
            var key = PackageKey(row.Item);
            if (!rows.TryAdd(key, row))
                continue;

            candidates.Add(new AutoUpdateCandidate(
                key,
                row.Name,
                row.SourceId,
                row.Item.Tier,
                row.CanInstall,
                row.IsManualOnly,
                row.IsCritical,
                row.IsIgnored,
                row.IsSnoozed,
                _installQueue.RequiresElevation(row.Item, InstallAction.Install),
                AutoUpdateSelector.IsOwnApp(row.Item.Id, row.Name),
                _installBlockers.Detect(row.Item, snapshot)?.ProcessNames ?? [],
                InstallsWholeSource: _sources.FirstOrDefault(s => s.Id == row.SourceId)?.InstallsWholeSource ?? false));
        }

        // The candidates carry the running programs themselves; the selector only asks whether there are any.
        return (AutoUpdateSelector.Select(candidates, settings, isRunning: _ => true), rows);
    }

    private static PromptLine PromptLineFor(UpdateRowViewModel row, bool needsAdmin) => new(
        row.Name,
        row.HasInstalledVersion ? $"{row.InstalledVersion} → {row.AvailableVersion}" : row.AvailableVersion ?? string.Empty,
        needsAdmin);

    /// <summary>Ask mode: one small window with the matching updates. "Install now" goes the normal way, "Open app" shows the table with them ticked, anything else changes nothing.</summary>
    private async Task AskAboutUpdatesAsync(
        AutoUpdateSelection selection, Dictionary<string, UpdateRowViewModel> rows, CancellationToken cancellationToken)
    {
        // The selector hands admin rows over inside Install in this mode: the user is present and sees the UAC prompt.
        if (selection.Install.Count == 0)
            return;

        var keys = selection.Install.Select(c => c.Key).ToList();
        var lines = selection.Install.Select(c => PromptLineFor(rows[c.Key], c.NeedsAdmin)).ToList();
        var choice = await AutomationPrompts.AskAsync(AutomationPromptViewModel.ForUpdates(lines), cancellationToken);

        switch (choice)
        {
            case PromptChoice.Primary:
                _logging.Info($"Automatic update run: the user chose to install {keys.Count} update(s) now.");

                // The user answered, so they are here: an administrator request is theirs to confirm, never the service's.
                if (_elevated is not null)
                    _elevated.ServiceRoute = null;

                // The user's own click: not background work, whatever scope the run is still in.
                using (BackgroundScope.Suppress())
                    await EnqueueInstallCoreAsync(LiveRows(keys), automaticRun: false);
                break;

            case PromptChoice.OpenApp:
                _logging.Info("Automatic update run: the user opened the app with the matching updates selected.");
                SelectOnly(LiveRows(keys));
                OpenAppRequested?.Invoke();
                break;

            default:
                _logging.Info("Automatic update run: not now, nothing was installed.");
                break;
        }
    }

    /// <summary>
    /// Automatic mode: installs the selection with no window at all. Rows that need admin rights run only when the service
    /// can start the elevated worker; otherwise they go to the "admin parts skipped" window. A program that is running is
    /// never closed: its row is skipped and counted in the balloon.
    /// </summary>
    private async Task InstallAutomaticallyAsync(
        AutoUpdateSelection selection, Dictionary<string, UpdateRowViewModel> rows, CancellationToken cancellationToken)
    {
        var toInstall = selection.Install.Select(c => rows[c.Key]).ToList();
        var adminRows = selection.AdminRows.Select(c => rows[c.Key]).ToList();
        var skippedRunning = selection.SkippedRunning.Select(c => rows[c.Key]).ToList();
        var skippedAdmin = new List<UpdateRowViewModel>();
        var lease = new AdminWorkerLease();
        var queued = new List<UpdateRowViewModel>();

        try
        {
            if (adminRows.Count > 0)
            {
                if (await StartAdminWorkerForAutomaticRunAsync(lease, cancellationToken))
                    toInstall.AddRange(adminRows);
                else
                    skippedAdmin.AddRange(adminRows);
            }

            if (toInstall.Count > 0)
            {
                var result = await EnqueueInstallCoreAsync(toInstall, automaticRun: true);
                queued.AddRange(result.Queued);
                skippedRunning.AddRange(result.SkippedRunning);
                await WaitForRowsAsync(result.Queued, cancellationToken);
            }
        }
        finally
        {
            await ReleaseAdminWorkerAsync(lease, cancellationToken);
        }

        ReportAutomaticRun(queued, skippedRunning, skippedAdmin);

        if (skippedAdmin.Count > 0)
            await (AdminSkippedHandler?.Invoke(skippedAdmin) ?? OfferSkippedAdminAsync(skippedAdmin, cancellationToken));
    }

    /// <summary>The source key the update rows carry in the "admin parts skipped" window.</summary>
    internal const string AdminSkippedSourceUpdates = "updates";

    /// <summary>
    /// Shows the one window that offers the skipped admin rows. "Give admin rights now" runs exactly these rows with one
    /// Windows prompt; dismissing or letting it time out runs nothing, and the rows return on the next scan.
    /// </summary>
    private async Task OfferSkippedAdminAsync(IReadOnlyList<UpdateRowViewModel> rows, CancellationToken cancellationToken)
    {
        _logging.Info($"Automatic update run: {rows.Count} update(s) need admin rights and were skipped, offering them in a window.");
        var entries = rows
            .Select(row => new AdminSkippedEntry(row.Name, PromptLineFor(row, needsAdmin: true).Detail, AdminSkippedSourceUpdates, PackageKey(row.Item)))
            .ToList();
        var grants = new Dictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>>(StringComparer.Ordinal)
        {
            [AdminSkippedSourceUpdates] = GrantAdminForUpdatesAsync,
        };

        using var prompt = AutomationPromptViewModel.ForAdminSkipped(entries, grants);
        if (await AutomationPrompts.AskAsync(prompt, cancellationToken) != PromptChoice.Primary)
        {
            _logging.Info("Automatic update run: the skipped admin updates were dismissed.");
            return;
        }

        await prompt.RunGrantsAsync((source, ex) => _logging.Warn($"Giving admin rights to '{source}' failed: {ex.Message}"));
    }

    /// <summary>
    /// The update source's answer to "Give admin rights now": the user is present, so the elevated worker is started with the
    /// usual Windows prompt (never the service's route) and exactly the entries' rows that still exist are installed. A
    /// declined prompt runs nothing and is logged once. Programs that are running are still never closed.
    /// </summary>
    private async Task GrantAdminForUpdatesAsync(IReadOnlyList<AdminSkippedEntry> entries)
    {
        var rows = LiveRows(entries.Select(entry => entry.ItemId).OfType<string>()).Where(row => row.CanInstall).ToList();
        if (rows.Count == 0)
        {
            _logging.Info("Automatic update run: the skipped admin updates are gone, nothing to run.");
            return;
        }

        if (_elevated is null)
            return;

        var route = _elevated.ServiceRoute;
        _elevated.ServiceRoute = null;
        try
        {
            if (!await _elevated.EnsureStartedAsync(CancellationToken.None, force: true))
            {
                _logging.Info("Automatic update run: admin rights were not given, the skipped updates were not run.");
                return;
            }

            var result = await EnqueueInstallCoreAsync(rows, automaticRun: true);
            await WaitForRowsAsync(result.Queued, CancellationToken.None);
            await WaitUntilInstallIdleAsync(CancellationToken.None);
            ReportAutomaticRun(result.Queued, result.SkippedRunning, []);
        }
        finally
        {
            _elevated.ServiceRoute = route;
        }
    }

    /// <summary>Waits (bounded) for the install loop's tail, which runs a moment after the last row ends.</summary>
    private async Task WaitUntilInstallIdleAsync(CancellationToken cancellationToken)
    {
        for (var waited = 0; IsInstalling && waited < 120 && !cancellationToken.IsCancellationRequested; waited++)
            await Task.Delay(AutoUpdatePollInterval, CancellationToken.None);
    }

    /// <summary>What an automatic run changed for the worker: the route it borrowed and whether it started the worker.</summary>
    private sealed class AdminWorkerLease
    {
        public bool BorrowedRoute { get; set; }

        public bool StartedWorker { get; set; }
    }

    /// <summary>
    /// True when the elevated worker is up for this run. Only the service can start it: there is no consent prompt in an
    /// automatic run, so a missing service, a standard account or an answer of "no admin" gives false and the rows are skipped.
    /// The route stays set for the whole run, so a worker that drops halfway is never restarted through a prompt.
    /// </summary>
    private async Task<bool> StartAdminWorkerForAutomaticRunAsync(AdminWorkerLease lease, CancellationToken cancellationToken)
    {
        if (_elevated is null)
            return false;

        var viaService = AutomaticRoute() == BackgroundRoute.Service;

        // The route is borrowed before anything else: a service worker that outlived an earlier run is only usable for this
        // run while its route is set (without it the job would be sent to the consent prompt), and a worker the user's own
        // prompt started needs no route.
        if (viaService && _elevated.ServiceRoute is null)
        {
            _elevated.ServiceRoute = ServiceControlClient.RouteFor("update", _logging);
            lease.BorrowedRoute = true;
        }

        if (_elevated.IsRunning && (!_elevated.IsServiceSession || _elevated.ServiceRoute is not null))
            return true;

        if (!viaService)
        {
            _logging.Info("Automatic update run: no background service, so updates that need admin rights are not run.");
            return false;
        }

        try
        {
            if (!await _elevated.EnsureStartedAsync(cancellationToken, force: true))
            {
                _logging.Info("Automatic update run: the service did not start the elevated worker.");
                return false;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logging.Warn($"Automatic update run: starting the elevated worker failed: {ex.Message}");
            return false;
        }

        lease.StartedWorker = true;
        return true;
    }

    /// <summary>Gives the borrowed route back and lets go of a worker this run started once the batch is over, so a later admin action of the user gets the usual prompt and not the service's restricted worker.</summary>
    private async Task ReleaseAdminWorkerAsync(AdminWorkerLease lease, CancellationToken cancellationToken)
    {
        if (_elevated is null)
            return;

        try
        {
            if (lease.StartedWorker)
            {
                await WaitUntilInstallIdleAsync(cancellationToken);

                if (!IsInstalling)
                    await _elevated.EndSessionAsync();
            }
        }
        finally
        {
            if (lease.BorrowedRoute)
                _elevated.ServiceRoute = null;
        }
    }

    /// <summary>Waits until none of the rows is queued or running any more. A stop by the user ends it too, the rows then rest.</summary>
    private async Task WaitForRowsAsync(IReadOnlyList<UpdateRowViewModel> rows, CancellationToken cancellationToken)
    {
        while (rows.Any(row => row.InstallState is RowInstallState.Queued or RowInstallState.Running))
            await Task.Delay(AutoUpdatePollInterval, cancellationToken);
    }

    /// <summary>One balloon for the whole run: what was updated, what waited because it runs, what failed. Rows that need admin rights are the "admin parts skipped" window's business.</summary>
    private void ReportAutomaticRun(
        IReadOnlyList<UpdateRowViewModel> queued, IReadOnlyList<UpdateRowViewModel> skippedRunning, IReadOnlyList<UpdateRowViewModel> skippedAdmin)
    {
        var updated = queued.Where(row => row.InstallState == RowInstallState.Succeeded)
            .Select(row => row.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var failed = queued.Where(row => row.InstallState is RowInstallState.Failed or RowInstallState.NeedsManualWork)
            .Select(row => row.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var skippedKeys = skippedRunning.Select(row => PackageKey(row.Item)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        _logging.Info(
            $"Automatic update run finished: {updated.Count} updated, {failed} failed, {skippedKeys.Count} skipped because running, "
            + $"{skippedAdmin.Count} need admin rights.");

        var message = _notifications.NotifyAutomaticRun(updated, skippedKeys.Count, failed);
        _balloonSelection = message is null || skippedKeys.Count == 0 ? null : (skippedKeys, message, _clock.GetUtcNow());
    }

    /// <summary>The tray balloon of the last automatic run was clicked: the rows it skipped are the only ones selected. Another balloon in between, or half an hour, forgets them.</summary>
    public void SelectRowsOfLastBalloon()
    {
        if (_balloonSelection is not { } selection)
            return;

        _balloonSelection = null;
        if (_clock.GetUtcNow() - selection.At > BalloonSelectionLife)
            return;

        SelectOnly(LiveRows(selection.Keys));
    }

    /// <summary>A balloon that is not the automatic run's own ends the pending selection: a click on it must not select rows it never spoke about.</summary>
    private void ForgetBalloonSelectionOnOtherBalloon(string title, string message)
    {
        if (_balloonSelection is { } selection && !string.Equals(selection.Message, message, StringComparison.Ordinal))
            _balloonSelection = null;
    }

    private List<UpdateRowViewModel> LiveRows(IEnumerable<string> keys) =>
        [.. keys.Select(key => _rowsByKey.TryGetValue(key, out var row) ? row : null).OfType<UpdateRowViewModel>()];

    /// <summary>Ticks exactly these rows and clears every other tick.</summary>
    private void SelectOnly(IReadOnlyList<UpdateRowViewModel> rows)
    {
        SetSelected(Updates.Where(row => row.IsSelected && !rows.Contains(row)).ToList(), selected: false);
        SetSelected(rows.Where(row => row.CanInstall).ToList(), selected: true);
        RefreshSelectionState();
    }

    bool IRowActions.AutoUpdateLimitedToList => _settings.Current.Automation.Update.OnlyListed;

    bool IRowActions.IsAutoUpdateListed(UpdateRowViewModel row) =>
        ContainsKey(_settings.Current.Automation.Update.ListedKeys, PackageKey(row.Item));

    bool IRowActions.IsAutoUpdateNever(UpdateRowViewModel row) =>
        ContainsKey(_settings.Current.Automation.Update.ExcludedKeys, PackageKey(row.Item));

    /// <summary>Puts the package on the list the run is limited to, or takes it off. Listing it also lifts a "never".</summary>
    void IRowActions.ToggleAutoUpdateListed(UpdateRowViewModel row)
    {
        var update = _settings.Current.Automation.Update;
        var key = PackageKey(row.Item);
        if (ContainsKey(update.ListedKeys, key))
            RemoveKey(update.ListedKeys, key);
        else
        {
            update.ListedKeys.Add(key);
            RemoveKey(update.ExcludedKeys, key);
        }

        row.RefreshAutoUpdateState();
        Persist();
    }

    /// <summary>Excludes the package from the run, or lifts that. Excluding it also takes it off the list.</summary>
    void IRowActions.ToggleAutoUpdateNever(UpdateRowViewModel row)
    {
        var update = _settings.Current.Automation.Update;
        var key = PackageKey(row.Item);
        if (ContainsKey(update.ExcludedKeys, key))
            RemoveKey(update.ExcludedKeys, key);
        else
        {
            update.ExcludedKeys.Add(key);
            RemoveKey(update.ListedKeys, key);
        }

        row.RefreshAutoUpdateState();
        Persist();
    }

    private static bool ContainsKey(List<string> keys, string key) => keys.Contains(key, StringComparer.OrdinalIgnoreCase);

    private static void RemoveKey(List<string> keys, string key) => keys.RemoveAll(existing => string.Equals(existing, key, StringComparison.OrdinalIgnoreCase));
}

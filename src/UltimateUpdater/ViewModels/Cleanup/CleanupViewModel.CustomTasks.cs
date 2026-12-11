using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.ViewModels.Cleanup;

// The "Custom tasks" section: rows that follow the task store, and the commands behind its Add, Edit and Delete entries.
public partial class CleanupViewModel
{
    /// <summary>Opens the editor: with a task to change it, with null to write a new one. Set by the window; without one the entries do nothing.</summary>
    internal Action<CustomCleanupTask?>? EditTaskRequested { get; set; }

    /// <summary>Asks whether the named task may be deleted. Set by the window; without one nothing is ever deleted.</summary>
    internal Func<string, bool>? ConfirmTaskDeletion { get; set; }

    /// <summary>The store changed while a run was in flight: its rows are swapped once the run is over, so the picture of the run stays as it was started.</summary>
    private bool _customRowsPending;

    /// <summary>Rows that appeared or changed while a scan was running or after a run: measured as soon as a quiet moment allows.</summary>
    private readonly List<CleanupItemViewModel> _customUnmeasured = [];

    /// <summary>The store behind the custom tasks section, for the editor window; null when this view model has none.</summary>
    internal CustomCleanupTaskStore? CustomTaskStore => _customTasks;

    [RelayCommand]
    private void AddCustomTask() => EditTaskRequested?.Invoke(null);

    [RelayCommand]
    private void EditCustomTask(CleanupItemViewModel? item)
    {
        if (item is { IsCustomTask: true, Target.CustomTask: { } task } && Items.Contains(item))
            EditTaskRequested?.Invoke(task.Copy());
    }

    [RelayCommand]
    private void DeleteCustomTask(CleanupItemViewModel? item)
    {
        if (_customTasks is null || item is not { IsCustomTask: true, Target.CustomTask: { } task } || !Items.Contains(item))
            return;

        if (ConfirmTaskDeletion?.Invoke(task.Name) != true)
            return;

        _customTasks.Delete(task.Id);
    }

    private void OnCustomTasksChanged(object? sender, EventArgs e)
    {
        if (_catalogDispatcher.CheckAccess())
            RebuildCustomRows();
        else
            _catalogDispatcher.BeginInvoke(RebuildCustomRows);
    }

    /// <summary>Makes the section match the store. A task that is unchanged keeps its row, tick and figure; a renamed one keeps them too; a new or changed one gets a fresh, unticked row, so an edit never rides on a tick given for the old version of the task.</summary>
    internal void RebuildCustomRows()
    {
        if (_customTasks is null || IsCatalogLoading || CatalogLoadFailed)
            return;

        if (IsCleaning || _runClaimed)
        {
            _customRowsPending = true;
            return;
        }

        _customRowsPending = false;
        var group = Groups.FirstOrDefault(g => g.KeepsWhenEmpty);
        if (group is null)
            return;

        var existing = Items.Where(i => i.IsCustomTask).ToDictionary(i => i.Target.CustomTask!.Id);
        var rows = new List<CleanupItemViewModel>();
        var fresh = new List<CleanupItemViewModel>();
        foreach (var target in CleanupCatalog.CustomTaskTargets(_customTasks.All()))
        {
            var task = target.CustomTask!;
            if (existing.TryGetValue(task.Id, out var row)
                && CustomTaskDefinitionHash.Compute(row.Target.CustomTask!) == CustomTaskDefinitionHash.Compute(task))
            {
                if (!string.Equals(row.Target.CustomTask!.Name, task.Name, StringComparison.Ordinal))
                    row.ApplyCustomTarget(target);

                rows.Add(row);
                continue;
            }

            var created = CreateItem(target);
            rows.Add(created);
            fresh.Add(created);
        }

        Items = [.. Items.Where(i => !i.IsCustomTask), .. rows];
        group.ReplaceItems(rows);
        _customUnmeasured.RemoveAll(i => !rows.Contains(i));
        _customUnmeasured.AddRange(fresh);

        if (fresh.Count > 0 && !group.IsExpanded)
            group.IsExpanded = true;

        if (IsFilterActive)
            ApplyFilterToRows(openMatchingSections: false);
        else
            group.RefreshFilter();

        RefreshTotals();
        MeasureNewCustomRows();
    }

    /// <summary>A task that asks for administrator rights runs in a helper of its own: the Windows prompt is always shown for it and it never borrows the shared helper. A prompt turned down leaves it untouched and says so on the row.</summary>
    private async Task<CleanupOutcome> CleanElevatedCustomTaskAsync(CustomCleanupTask task, CancellationToken cancellationToken)
    {
        // Kept while it runs, so Pause and Stop reach the helper of this task too.
        var handle = new ElevatedJobHandle();
        _cleanJobs.Add(handle);
        if (IsPaused)
            _ = handle.PauseAsync();

        CustomTaskRunResult result;
        try
        {
            result = await CustomTaskElevatedRunner.RunAsync(
                task, _elevated is not null, () => new ElevatedHost(_logging), _logging, cancellationToken,
                backgroundPriority: false, CleanupElevationPolicy.PromptAllowed, handle);
        }
        finally
        {
            _cleanJobs.Remove(handle);
        }

        if (result.RefusedReasonKey == CustomTaskElevatedRunner.AdminDeclinedReasonKey)
        {
            _logging.Warn($"Cleanup: '{CleanupCatalog.CustomTaskId(task.Id)}' skipped, administrator rights were not given.");
            return CleanupOutcome.AdminRequired;
        }

        return CleanupService.OutcomeOf(result);
    }

    /// <summary>Measures the rows that have no figure yet, as one quiet pass. Waits while a scan runs or the run is over (a rescan after a run covers every row anyway).</summary>
    private void MeasureNewCustomRows()
    {
        if (_customUnmeasured.Count == 0 || Phase != CleanupPhase.Choosing || !CanRescan())
            return;

        var subset = _customUnmeasured.Where(Items.Contains).ToList();
        _customUnmeasured.Clear();
        _ = StartSubsetScanAsync(subset);
    }

    /// <summary>Called when a scan or a run ends: applies a store change that arrived meanwhile and measures what is new.</summary>
    private void AfterScanOrRunForCustomRows()
    {
        if (_customTasks is null)
            return;

        _catalogDispatcher.BeginInvoke(() =>
        {
            if (_customRowsPending)
                RebuildCustomRows();
            else
                MeasureNewCustomRows();
        });
    }
}

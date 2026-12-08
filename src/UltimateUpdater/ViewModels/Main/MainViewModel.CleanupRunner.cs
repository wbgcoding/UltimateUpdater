using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.ViewModels.Main;

// The way in for an unattended cleanup (command line, schedule): one runner per session, each run on its own view model.
public partial class MainViewModel
{
    private CleanupHeadlessRunner? _cleanupRunner;
    private CleanupProfileStore? _cleanupProfiles;
    private CustomCleanupTaskStore? _customCleanupTasks;
    private CustomCleanupExecutor? _customCleanupExecutor;

    /// <summary>The user's cleanup profiles, kept in the settings.</summary>
    internal CleanupProfileStore CleanupProfiles => _cleanupProfiles ??= new CleanupProfileStore(_settings, _logging);

    /// <summary>The user's custom cleanup tasks, kept in the settings.</summary>
    internal CustomCleanupTaskStore CustomCleanupTasks => _customCleanupTasks ??= new CustomCleanupTaskStore(_settings, _logging);

    /// <summary>Runs custom cleanup tasks.</summary>
    internal CustomCleanupExecutor CustomCleanupExecutor => _customCleanupExecutor ??= new CustomCleanupExecutor(_logging);

    /// <summary>Runs a cleanup nobody watches. Each run gets a view model of its own, so it never disturbs an open cleanup window, and shares the run gate with that window.</summary>
    internal CleanupHeadlessRunner CleanupRunner => _cleanupRunner ??= new CleanupHeadlessRunner(
        CreateCleanupViewModel, CleanupProfiles, _logging, CustomCleanupTasks, CustomCleanupExecutor, elevated: _elevated,
        dedicatedHost: () => new ElevatedHost(_logging) { ServiceRoute = _customTaskServiceRoute });
}

using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// What an unattended run (CleanupHeadlessRunner) needs from the view model: the flags that keep it from asking
// anything, the run gate lease, and the report a finished run hands to whoever listens.
public partial class CleanupViewModel
{
    /// <summary>True for a run nobody watches (<see cref="CleanupHeadlessRunner"/>): no dialog is ever shown, and the elevated helper is reached only as <see cref="UnattendedElevation"/> allows.</summary>
    internal bool Unattended { get; set; }

    /// <summary>How an unattended run may reach the rows that need administrator rights. Only read while <see cref="Unattended"/> is set.</summary>
    internal CleanupElevationPolicy UnattendedElevation { get; set; }

    /// <summary>Measuring runs at low priority. Only the measuring: a clean is asynchronous, and a background scope may only wrap code without an await.</summary>
    internal bool BackgroundPriority { get; set; }

    /// <summary>Who started an unattended run (for example <c>cli</c>); null for a run from the window. Written into the history entry.</summary>
    internal string? RunOrigin { get; set; }

    /// <summary>The run gate lease an unattended runner already holds. When set, <see cref="RunCleanupAsync"/> uses it and takes nothing; the runner releases it.</summary>
    internal IDisposable? RunGateLease { get; set; }

    /// <summary>Cancels the run from outside: the run's own token is linked to it, so a cancel that arrives before Stop could reach the run still ends it.</summary>
    internal CancellationToken RunCancellation { get; set; }

    /// <summary>Raised once at the end of every run that started, from the window or unattended, after it was recorded. The outcome is Completed, CompletedWithSkips or Stopped.</summary>
    public event EventHandler<CleanupRunReport>? RunCompleted;

    /// <summary>The elevated helper may be started (which raises the UAC prompt): always for the window, only on <see cref="CleanupElevationPolicy.PromptAllowed"/> for an unattended run.</summary>
    private bool AllowHelperStart =>
        !Unattended || UnattendedElevation == CleanupElevationPolicy.PromptAllowed || ServiceOnlyReady;

    /// <summary>The policy is <see cref="CleanupElevationPolicy.ServiceOnly"/> and the helper has a service route, so starting it never shows a prompt.</summary>
    private bool ServiceOnlyReady =>
        UnattendedElevation == CleanupElevationPolicy.ServiceOnly && _elevated is { ServiceRoute: not null };

    /// <summary>The running elevated helper can take rows: it runs, and an unattended run is not under <see cref="CleanupElevationPolicy.Never"/>.</summary>
    private bool HelperUsable =>
        _elevated is { IsRunning: true } && !(Unattended && UnattendedElevation == CleanupElevationPolicy.Never);

    /// <summary>Whether a row that needs administrator rights can be handed to a helper in this unattended run: the process is elevated, the policy lets the helper be started, or it already runs and the policy allows using it. The runner leaves every other such row out, so nothing runs half as the wrong user.</summary>
    internal bool AdminRowsReachable =>
        ElevationService.IsElevated
        || UnattendedElevation switch
        {
            CleanupElevationPolicy.PromptAllowed => _elevated is not null,
            CleanupElevationPolicy.OnlyIfHelperRunning => _elevated is { IsRunning: true },
            CleanupElevationPolicy.ServiceOnly => ServiceOnlyReady,
            _ => false,
        };

    /// <summary>Measures only the given rows through the same pass as a rescan of them. An unattended run ticks a few rows; measuring the rest would only cost time.</summary>
    internal Task StartScanOfAsync(IReadOnlyList<CleanupItemViewModel> rows) =>
        StartScanTrackedAsync(ScanMode.Subset, rows);

    private void RaiseRunCompleted(IReadOnlyList<CleanupItemViewModel> ran, bool stopped, TimeSpan duration)
    {
        var handler = RunCompleted;
        if (handler is null)
            return;

        var done = ran.Where(i => i.RunState == CleanupTargetState.Done).Select(i => i.Target.Id).ToList();
        var notDone = ran
            .Where(i => i.RunState is CleanupTargetState.Skipped or CleanupTargetState.Stopped or CleanupTargetState.Waiting)
            .Select(i => new CleanupNotDoneTarget(
                i.Target.Id,
                i.SkipReason?.Key ?? (i.RunState == CleanupTargetState.Stopped ? "CleanupStateStopped" : "CleanupStateSkipped")))
            .ToList();

        var outcome = stopped
            ? CleanupRunOutcome.Stopped
            : notDone.Count > 0 ? CleanupRunOutcome.CompletedWithSkips : CleanupRunOutcome.Completed;

        try
        {
            handler(this, new CleanupRunReport(outcome, FreedBytes, SkippedFiles, SkippedBytes, done, notDone, duration));
        }
        catch (Exception ex)
        {
            // A listener's failure must not turn a finished run into an error.
            _logging.Warn($"A cleanup run listener failed: {ex.Message}");
        }
    }
}

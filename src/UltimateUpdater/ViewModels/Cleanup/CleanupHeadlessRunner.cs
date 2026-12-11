using System.Diagnostics;
using System.Windows.Threading;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>
/// Runs a cleanup nobody watches: from a command line, a schedule or another program. It drives a throwaway
/// <see cref="CleanupViewModel"/> through the same scan and clean code the window uses, but never shows a dialog,
/// never runs an area <see cref="CleanupHeadlessRules"/> refuses, reaches the elevated helper only as the request's
/// <see cref="CleanupElevationPolicy"/> allows, and shares <see cref="CleanupRunGate"/> with the window so two
/// cleanups never run side by side. It must be called on the UI thread (it needs the dispatcher the view model
/// lives on); an area it leaves out is named in the report with the reason, never dropped silently.
/// </summary>
public sealed partial class CleanupHeadlessRunner(
    Func<CleanupViewModel> createViewModel, CleanupProfileStore profiles, LoggingService logging,
    CustomCleanupTaskStore tasks, CustomCleanupExecutor executor, CleanupHistoryService? history = null,
    ElevatedHost? elevated = null, Func<ElevatedHost>? dedicatedHost = null) : IHeadlessCleanupRunner
{
    private readonly CleanupHistoryService _history = history ?? new CleanupHistoryService(logging);

    /// <summary>Resource key of the reason for an area that needs a person to look at it first.</summary>
    internal const string NotAutomaticReasonKey = "CleanupNotDoneNotAutomatic";

    /// <summary>Resource key of the reason for an area that needs administrator rights the request does not allow.</summary>
    internal const string NeedsAdminReasonKey = "CleanupNeedsAdminSkipped";

    /// <summary>
    /// Cleans what the request names. Takes the run gate first and answers <see cref="CleanupRunOutcome.Busy"/> when
    /// another cleanup holds it. Measures the chosen areas, then cleans them; the report says what was freed and
    /// which wanted areas were not cleaned and why. Cancelling the token stops the run like the window's Stop button
    /// and reports <see cref="CleanupRunOutcome.Stopped"/>. Never throws for a failed run: that is
    /// <see cref="CleanupRunOutcome.Failed"/> with the cause in the log. A caller that wants the user to see the
    /// figures first calls <see cref="PreviewAsync"/>, shows them, and only then calls this with the same request.
    /// </summary>
    public async Task<CleanupRunReport> RunAsync(CleanupRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureOnDispatcher();

        var clock = Stopwatch.StartNew();
        var lease = CleanupRunGate.TryEnter("headless:" + request.Origin);
        if (lease is null)
        {
            logging.Info($"Cleanup run ({request.Origin}) not started: another cleanup is running ({CleanupRunGate.Owner}).");
            return Summarise(request, CleanupRunOutcome.Busy, clock);
        }

        CleanupViewModel? viewModel = null;
        try
        {
            viewModel = Configure(createViewModel(), request, lease, cancellationToken);
            var plan = await PlanAsync(viewModel, request);
            if (plan.Early is { } early)
                return Summarise(request, early, clock, plan.NotDone);

            if (plan.Ticked.Count == 0)
                return Summarise(request, CleanupRunOutcome.NothingSelected, clock, plan.NotDone);

            using var stopOnCancel = RegisterStop(viewModel, cancellationToken);

            await viewModel.StartScanOfAsync(plan.Ticked);
            if (cancellationToken.IsCancellationRequested)
                return Summarise(request, CleanupRunOutcome.Stopped, clock, plan.NotDone);

            CleanupRunReport? finished = null;
            viewModel.RunCompleted += (_, report) => finished = report;
            await viewModel.RunCleanupAsync();

            if (finished is null)
            {
                // The run never started, or the caller stopped it before it could.
                return Summarise(
                    request,
                    cancellationToken.IsCancellationRequested ? CleanupRunOutcome.Stopped : CleanupRunOutcome.Failed,
                    clock,
                    plan.NotDone);
            }

            var notDone = finished.NotDone.Concat(plan.NotDone).ToList();
            var outcome = finished.Outcome == CleanupRunOutcome.Stopped
                ? CleanupRunOutcome.Stopped
                : notDone.Count > 0 ? CleanupRunOutcome.CompletedWithSkips : CleanupRunOutcome.Completed;

            return Summarise(
                request, outcome, clock, notDone, finished.FreedBytes, finished.SkippedFiles, finished.SkippedBytes,
                finished.DoneTargetIds);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Summarise(request, CleanupRunOutcome.Stopped, clock);
        }
        catch (Exception ex)
        {
            logging.Error($"Cleanup run ({request.Origin}) failed.", ex);
            return Summarise(request, CleanupRunOutcome.Failed, clock);
        }
        finally
        {
            viewModel?.Discard();
            lease.Dispose();
        }
    }

    /// <summary>
    /// Measures what <see cref="RunAsync"/> would clean for the same request, without cleaning anything: the
    /// flow for a caller that wants the user to see the figures first is <c>PreviewAsync</c>, show, then
    /// <c>RunAsync</c> with the same request. The run gate is held for the measuring only, so another cleanup can
    /// start right after. An area the run would leave out is listed with <c>WillRun = false</c> and its reason, and
    /// is not measured. Cancelling the token ends the measuring as <see cref="CleanupRunOutcome.Stopped"/>.
    /// </summary>
    public async Task<CleanupPreview> PreviewAsync(CleanupRunRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureOnDispatcher();

        var lease = CleanupRunGate.TryEnter("headless:" + request.Origin + ":preview");
        if (lease is null)
        {
            logging.Info($"Cleanup preview ({request.Origin}) not started: another cleanup is running ({CleanupRunGate.Owner}).");
            return Previewed(CleanupRunOutcome.Busy, []);
        }

        CleanupViewModel? viewModel = null;
        try
        {
            viewModel = Configure(createViewModel(), request, lease, cancellationToken);
            var plan = await PlanAsync(viewModel, request);
            if (plan.Early is { } early)
                return Previewed(early, []);

            if (plan.Ticked.Count == 0)
                return Previewed(CleanupRunOutcome.NothingSelected, plan.LeftOutRows, plan.NotDone);

            using var stopOnCancel = RegisterStop(viewModel, cancellationToken);

            await viewModel.StartScanOfAsync(plan.Ticked);
            if (cancellationToken.IsCancellationRequested)
                return Previewed(CleanupRunOutcome.Stopped, []);

            var rows = plan.Ticked
                .Select(i => new CleanupPreviewRow(i.Target.Id, i.Title, i.Bytes, i.Target.NeedsElevation, true))
                .Concat(plan.LeftOutRows)
                .ToList();
            return Previewed(
                plan.NotDone.Count > 0 ? CleanupRunOutcome.CompletedWithSkips : CleanupRunOutcome.Completed,
                rows,
                plan.NotDone,
                viewModel.EstimateDuration(plan.Ticked));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Previewed(CleanupRunOutcome.Stopped, []);
        }
        catch (Exception ex)
        {
            logging.Error($"Cleanup preview ({request.Origin}) failed.", ex);
            return Previewed(CleanupRunOutcome.Failed, []);
        }
        finally
        {
            viewModel?.Discard();
            lease.Dispose();
        }
    }

    private CleanupPreview Previewed(
        CleanupRunOutcome outcome, IReadOnlyList<CleanupPreviewRow> rows,
        IReadOnlyList<CleanupNotDoneTarget>? notDone = null, TimeSpan? estimatedDuration = null)
    {
        var preview = new CleanupPreview(
            outcome, rows.Where(r => r.WillRun).Sum(r => r.Bytes), rows, notDone ?? [], estimatedDuration);
        logging.Info(
            $"Cleanup preview: {outcome}, {ByteSize.Format(preview.FoundBytes)} found, "
            + $"{preview.Rows.Count(r => r.WillRun)} to clean, {preview.NotDone.Count} left out.");
        return preview;
    }

    /// <summary>The unattended switches on a fresh view model: nothing it does may ask a question or start the helper on its own.</summary>
    private static CleanupViewModel Configure(
        CleanupViewModel viewModel, CleanupRunRequest request, IDisposable lease, CancellationToken cancellationToken)
    {
        viewModel.Unattended = true;
        viewModel.UnattendedElevation = request.Elevation;
        viewModel.BackgroundPriority = request.BackgroundPriority;
        viewModel.RunOrigin = request.Origin;
        viewModel.RunGateLease = lease;
        viewModel.RunCancellation = cancellationToken;
        return viewModel;
    }

    /// <summary>What a request resolves to once the catalogue exists: the rows to clean, and the wanted ones that are left out.</summary>
    /// <param name="Early">Set when nothing can run (unknown profile, broken catalogue); the other members are then empty.</param>
    /// <param name="Ticked">The rows that run, each allowed unattended and reachable under the elevation policy.</param>
    /// <param name="AdminSkipped">Wanted, allowed rows left out because they need administrator rights the policy does not give.</param>
    /// <param name="Refused">Wanted rows <see cref="CleanupHeadlessRules"/> refuses.</param>
    private sealed record Plan(
        CleanupRunOutcome? Early,
        IReadOnlyList<CleanupItemViewModel> Ticked,
        IReadOnlyList<CleanupItemViewModel> AdminSkipped,
        IReadOnlyList<CleanupItemViewModel> Refused)
    {
        public static Plan Stop(CleanupRunOutcome outcome) => new(outcome, [], [], []);

        /// <summary>The wanted rows the run leaves out, as unmeasured preview rows that will not run.</summary>
        public IReadOnlyList<CleanupPreviewRow> LeftOutRows { get; } =
        [
            .. Refused.Concat(AdminSkipped)
                .Select(i => new CleanupPreviewRow(i.Target.Id, i.Title, 0, i.Target.NeedsElevation, false)),
        ];

        public IReadOnlyList<CleanupNotDoneTarget> NotDone { get; } =
        [
            .. Refused.Select(i => new CleanupNotDoneTarget(i.Target.Id, NotAutomaticReasonKey)),
            .. AdminSkipped.Select(i => new CleanupNotDoneTarget(i.Target.Id, NeedsAdminReasonKey)),
        ];
    }

    /// <summary>
    /// Resolves the request against the catalogue and leaves exactly the rows that will run ticked. An id the
    /// catalogue does not know is logged and ignored; a profile that does not exist stops the run.
    /// </summary>
    private async Task<Plan> PlanAsync(CleanupViewModel viewModel, CleanupRunRequest request)
    {
        await viewModel.CatalogReadyTask;
        if (viewModel.CatalogLoadFailed)
        {
            logging.Warn($"Cleanup run ({request.Origin}) not started: the catalogue could not be built.");
            return Plan.Stop(CleanupRunOutcome.Failed);
        }

        IReadOnlyCollection<string> wanted;
        if (!string.IsNullOrWhiteSpace(request.ProfileId))
        {
            if (profiles.Find(request.ProfileId) is not { } profile)
            {
                logging.Warn($"Cleanup run ({request.Origin}) not started: no profile '{request.ProfileId}'.");
                return Plan.Stop(CleanupRunOutcome.ProfileNotFound);
            }

            wanted = profiles.ResolveSelection(profile.Id, viewModel.Items.Select(i => i.Target).ToList());
        }
        else
        {
            wanted = request.TargetIds ?? [];
        }

        var byId = new Dictionary<string, CleanupItemViewModel>(StringComparer.Ordinal);
        foreach (var item in viewModel.Items)
            byId.TryAdd(item.Target.Id, item);

        var ticked = new List<CleanupItemViewModel>();
        var adminSkipped = new List<CleanupItemViewModel>();
        var refused = new List<CleanupItemViewModel>();
        foreach (var id in wanted.Distinct(StringComparer.Ordinal))
        {
            if (!byId.TryGetValue(id, out var item))
            {
                logging.Warn($"Cleanup run ({request.Origin}): the area '{id}' does not exist and is ignored.");
                continue;
            }

            if (!CleanupHeadlessRules.AllowsUnattended(item.Target))
                refused.Add(item);
            else if (item.Target.NeedsElevation && !viewModel.AdminRowsReachable)
                adminSkipped.Add(item);
            else
                ticked.Add(item);
        }

        // Only the rows that run stay ticked: whatever the window last remembered must not leak into an unattended run.
        var runs = ticked.ToHashSet();
        foreach (var item in viewModel.Items)
            item.IsSelected = runs.Contains(item);

        return new Plan(null, ticked, adminSkipped, refused);
    }

    /// <summary>Ends the run as the window's Stop button would when the token is cancelled. Marshalled to the dispatcher the view model lives on.</summary>
    private static IDisposable RegisterStop(CleanupViewModel viewModel, CancellationToken cancellationToken)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        return cancellationToken.Register(() => dispatcher.BeginInvoke(() =>
        {
            viewModel.CancelScan();
            viewModel.StopCommand.Execute(null);
        }));
    }

    private CleanupRunReport Summarise(
        CleanupRunRequest request,
        CleanupRunOutcome outcome,
        Stopwatch clock,
        IReadOnlyList<CleanupNotDoneTarget>? notDone = null,
        long freedBytes = 0,
        int skippedFiles = 0,
        long skippedBytes = 0,
        IReadOnlyList<string>? done = null)
    {
        var report = new CleanupRunReport(
            outcome, freedBytes, skippedFiles, skippedBytes, done ?? [], notDone ?? [], clock.Elapsed);

        logging.Info(
            $"Cleanup run ({request.Origin}): {outcome}, freed {ByteSize.Format(report.FreedBytes)}, "
            + $"{report.DoneTargetIds.Count} done, {report.NotDone.Count} not done, {report.Duration.TotalSeconds:0.#} s.");
        return report;
    }

    private static void EnsureOnDispatcher()
    {
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            throw new InvalidOperationException("An automatic cleanup has to be started on the UI thread.");
    }
}

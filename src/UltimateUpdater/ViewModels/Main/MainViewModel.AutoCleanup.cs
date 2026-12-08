using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.ViewModels.Automation;

namespace UltimateUpdater.ViewModels.Main;

// The scheduled cleanup plans: one job per enabled plan, asking first or cleaning on its own, and the one window for the admin areas an automatic run left out.
public partial class MainViewModel
{
    private AutomaticRunContext? _automaticRunContext;
    private RoutedCleanupRunner? _routedCleanupRunner;
    private Dictionary<string, CleanupTarget>? _cleanupTargetsById;
    private readonly HashSet<string> _claimedOnce = [];

    /// <summary>The cleanup plans as scheduler jobs; read at every tick, so a changed plan applies without a restart.</summary>
    internal IReadOnlyList<IAutomationJob> CleanupPlanJobs()
    {
        var runner = _routedCleanupRunner ??= new RoutedCleanupRunner(this, CleanupRunner);
        return
        [
            .. _settings.Current.Automation.CleanupPlans
                .Where(plan => plan.Enabled)
                .Select(plan => new AutoCleanupJob(
                    plan, runner, AutomaticContext(), id => CleanupProfiles.Find(id)?.Name, CleanupAreaTitle)),
        ];
    }

    /// <summary>What the cleanup and task jobs use of the running app, built once.</summary>
    private AutomaticRunContext AutomaticContext() => _automaticRunContext ??= new AutomaticRunContext(
        _logging,
        () => WorkIsRunning,
        AutomaticRoute,
        (prompt, cancellationToken) => AutomationPrompts.AskAsync(prompt, cancellationToken),
        _notifications.NotifyMessage,
        OfferAdminSkippedEntriesAsync,
        () => OpenAppRequested?.Invoke(),
        ClaimOnce);

    /// <summary>True the first time a key is claimed in this session, so a message that repeats on every tick is told once.</summary>
    private bool ClaimOnce(string key)
    {
        lock (_claimedOnce)
            return _claimedOnce.Add(key);
    }

    /// <summary>The area's name as the cleanup window shows it; the id itself when the catalogue does not know it.</summary>
    private string CleanupAreaTitle(string targetId)
    {
        try
        {
            _cleanupTargetsById ??= CleanupCatalog.Build().GroupBy(target => target.Id, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logging.Warn($"Reading the cleanup catalogue for the admin window failed: {ex.Message}");
            return targetId;
        }

        if (!_cleanupTargetsById.TryGetValue(targetId, out var target))
            return targetId;

        var title = Loc[target.TitleKey];
        return target.TitleArguments.Count == 0
            ? title
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, title, [.. target.TitleArguments.Cast<object>()]);
    }

    /// <summary>
    /// Shows the one window that offers the steps an automatic run left out for want of administrator rights. "Give admin
    /// rights now" runs exactly these steps with one Windows prompt; dismissing or letting it time out runs nothing.
    /// </summary>
    private async Task OfferAdminSkippedEntriesAsync(
        IReadOnlyList<AdminSkippedEntry> entries,
        IReadOnlyDictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>> grants,
        CancellationToken cancellationToken)
    {
        using var prompt = AutomationPromptViewModel.ForAdminSkipped(entries, grants);
        if (await AutomationPrompts.AskAsync(prompt, cancellationToken) != PromptChoice.Primary)
        {
            _logging.Info("Automatic run: the skipped admin steps were dismissed.");
            return;
        }

        await prompt.RunGrantsAsync((source, ex) => _logging.Warn($"Giving admin rights to '{source}' failed: {ex.Message}"));
    }

    /// <summary>
    /// The real cleanup runner with the elevated helper's route set for the length of one run. A run that may use the
    /// service gets the service's route (never a consent prompt) and lets go of a helper it started; a run the user
    /// answered gets none, so any administrator request is theirs to confirm.
    /// </summary>
    private sealed class RoutedCleanupRunner(MainViewModel owner, IHeadlessCleanupRunner inner) : IHeadlessCleanupRunner
    {
        public Task<CleanupPreview> PreviewAsync(CleanupRunRequest request, CancellationToken cancellationToken) =>
            WithRouteAsync(request, () => inner.PreviewAsync(request, cancellationToken));

        public Task<CleanupRunReport> RunAsync(CleanupRunRequest request, CancellationToken cancellationToken) =>
            WithRouteAsync(request, () => inner.RunAsync(request, cancellationToken));

        public Task<CustomTaskRunReport> PreviewCustomTaskAsync(Guid taskId, CancellationToken cancellationToken) =>
            inner.PreviewCustomTaskAsync(taskId, cancellationToken);

        public Task<CustomTaskRunReport> RunCustomTaskAsync(Guid taskId, CancellationToken cancellationToken, bool backgroundPriority = true) =>
            inner.RunCustomTaskAsync(taskId, cancellationToken, backgroundPriority);

        private async Task<T> WithRouteAsync<T>(CleanupRunRequest request, Func<Task<T>> run)
        {
            var elevated = owner._elevated;
            if (elevated is null || request.Elevation is not (CleanupElevationPolicy.ServiceOnly or CleanupElevationPolicy.PromptAllowed))
                return await run();

            var previous = elevated.ServiceRoute;
            var wasRunning = elevated.IsRunning;
            elevated.ServiceRoute = request.Elevation == CleanupElevationPolicy.ServiceOnly
                ? ServiceControlClient.RouteFor(JobIdOf(request.Origin), owner._logging)
                : null;
            try
            {
                return await run();
            }
            finally
            {
                // A helper this run started for the service is not left behind for a later prompt-started action to find.
                if (request.Elevation == CleanupElevationPolicy.ServiceOnly && !wasRunning && elevated.IsRunning && !owner.WorkIsRunning)
                    await elevated.DisposeAsync();

                elevated.ServiceRoute = previous;
            }
        }

        /// <summary>The background job id the service knows a plan by: origin <c>plan:&lt;id&gt;</c> is job <c>cleanup-&lt;id&gt;</c>.</summary>
        private static string JobIdOf(string origin) =>
            origin.StartsWith("plan:", StringComparison.Ordinal) ? "cleanup-" + origin["plan:".Length..] : origin;
    }
}

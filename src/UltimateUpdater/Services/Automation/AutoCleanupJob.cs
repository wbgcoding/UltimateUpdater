using System.Globalization;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Formatting;
using UltimateUpdater.Services.Support;
using UltimateUpdater.ViewModels.Automation;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// What the scheduled cleanup jobs (a plan, an own task) need from the running app: whether other work is going on, who
/// wakes scheduled runs, the ask-first window, a balloon, the "admin parts skipped" window and the main window. Delegates
/// so a test can stand in for each.
/// </summary>
/// <param name="WorkIsRunning">An install, a cleanup or another job is working; a job stays due meanwhile.</param>
/// <param name="Route">Who wakes scheduled runs on this machine (the service decides whether admin areas may run).</param>
/// <param name="Ask">Shows the ask-first window and returns the answer.</param>
/// <param name="Notify">Shows a balloon (title, message).</param>
/// <param name="OfferAdminSkipped">Offers the skipped admin steps in the one window (entries, grant callback by source key).</param>
/// <param name="OpenApp">Shows the main window ("Open app" of the prompt).</param>
/// <param name="ClaimOnce">True the first time a key is asked in this session, false afterwards: a message told once.</param>
internal sealed record AutomaticRunContext(
    LoggingService Logging,
    Func<bool> WorkIsRunning,
    Func<BackgroundRoute> Route,
    Func<AutomationPromptViewModel, CancellationToken, Task<PromptChoice>> Ask,
    Action<string, string> Notify,
    Func<IReadOnlyList<AdminSkippedEntry>, IReadOnlyDictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>>, CancellationToken, Task> OfferAdminSkipped,
    Action OpenApp,
    Func<string, bool> ClaimOnce);

/// <summary>
/// One cleanup plan on its schedule: runs the plan's profile through the unattended cleanup runner, asking first or not
/// as the plan says, and tells how much was freed. It builds no path and deletes nothing itself; every cleanup rule stays
/// inside the runner. Areas that need administrator rights run through the background service when it is active and
/// are otherwise left out and offered in the "admin parts skipped" window.
/// </summary>
internal sealed class AutoCleanupJob(
    CleanupPlan plan,
    IHeadlessCleanupRunner runner,
    AutomaticRunContext context,
    Func<string, string?> profileName,
    Func<string, string> areaTitle) : IAutomationJob
{
    public string Id => "cleanup-" + plan.Id;

    public AutomationSchedule Schedule => plan.Schedule;

    private string Origin => "plan:" + plan.Id;

    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        if (context.WorkIsRunning())
        {
            context.Logging.Info($"Cleanup plan {plan.Id}: another run is going on, it stays due.");
            return false;
        }

        using var background = BackgroundScope.Enter();

        // The name doubles as the check that the profile still exists.
        if (profileName(plan.ProfileId) is not { } name)
        {
            ProfileGone();
            return true;
        }

        return plan.Mode == AutomationMode.Ask
            ? await AskFirstAsync(name, cancellationToken)
            : await RunAutomaticallyAsync(name, cancellationToken);
    }

    /// <summary>Ask mode: measures, shows what would be freed, and cleans only after "Clean up now" (the user is there, so the usual Windows prompt may appear).</summary>
    private async Task<bool> AskFirstAsync(string name, CancellationToken cancellationToken)
    {
        var request = new CleanupRunRequest(plan.ProfileId, null, CleanupElevationPolicy.PromptAllowed, true, Origin);
        var preview = await runner.PreviewAsync(request, cancellationToken);
        switch (preview.Outcome)
        {
            case CleanupRunOutcome.Busy:
                return false;
            case CleanupRunOutcome.ProfileNotFound:
                ProfileGone();
                return true;
        }

        var rows = preview.Rows.Where(row => row.WillRun).ToList();
        if (rows.Count == 0 || preview.Outcome is CleanupRunOutcome.Stopped or CleanupRunOutcome.Failed)
        {
            context.Logging.Info($"Cleanup plan {plan.Id}: nothing to ask about ({preview.Outcome}).");
            return true;
        }

        var lines = rows.Select(row => new PromptLine(row.Title, ByteSize.Format(row.Bytes), row.NeedsElevation)).ToList();
        using var prompt = AutomationPromptViewModel.ForCleanup(name, ByteSize.Format(preview.FoundBytes), lines);
        switch (await context.Ask(prompt, cancellationToken))
        {
            case PromptChoice.Primary:
                context.Logging.Info($"Cleanup plan {plan.Id}: the user chose to clean up now.");
                return await FinishAsync(
                    await runner.RunAsync(request with { BackgroundPriority = false }, cancellationToken), name, cancellationToken);

            case PromptChoice.OpenApp:
                context.Logging.Info($"Cleanup plan {plan.Id}: the user opened the app.");
                context.OpenApp();
                break;

            default:
                context.Logging.Info($"Cleanup plan {plan.Id}: not now, nothing was cleaned.");
                break;
        }

        return true;
    }

    /// <summary>Automatic mode: cleans with no window. Admin areas go through the service when it wakes scheduled runs, otherwise they are left out.</summary>
    private async Task<bool> RunAutomaticallyAsync(string name, CancellationToken cancellationToken)
    {
        var policy = context.Route() == BackgroundRoute.Service ? CleanupElevationPolicy.ServiceOnly : CleanupElevationPolicy.Never;
        var report = await runner.RunAsync(new CleanupRunRequest(plan.ProfileId, null, policy, true, Origin), cancellationToken);
        return await FinishAsync(report, name, cancellationToken);
    }

    /// <summary>Handles a finished run: stays due when busy, tells about a missing profile, balloons what was freed and offers the areas that needed admin rights.</summary>
    private async Task<bool> FinishAsync(CleanupRunReport report, string name, CancellationToken cancellationToken)
    {
        switch (report.Outcome)
        {
            case CleanupRunOutcome.Busy:
                return false;
            case CleanupRunOutcome.ProfileNotFound:
                ProfileGone();
                return true;
        }

        NotifyFreed(report, name);

        var skipped = report.NotDone
            .Where(entry => entry.ReasonKey == CleanupHeadlessRunner.NeedsAdminReasonKey)
            .Select(entry => entry.TargetId)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (skipped.Count > 0)
            await OfferSkippedAsync(skipped, name, cancellationToken);

        return true;
    }

    private async Task OfferSkippedAsync(IReadOnlyList<string> targetIds, string name, CancellationToken cancellationToken)
    {
        context.Logging.Info($"Cleanup plan {plan.Id}: {targetIds.Count} area(s) need admin rights and were left out, offering them in a window.");
        var entries = targetIds.Select(id => new AdminSkippedEntry(areaTitle(id), name, Id, id)).ToList();
        var grants = new Dictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>>(StringComparer.Ordinal)
        {
            [Id] = GrantAdminAsync,
        };

        await context.OfferAdminSkipped(entries, grants, cancellationToken);
    }

    /// <summary>
    /// The cleanup source's answer to "Give admin rights now": the user is present, so exactly the areas that were left
    /// out are cleaned, with the usual Windows prompt for the elevated helper. Nothing else the profile ticks is touched.
    /// </summary>
    internal async Task GrantAdminAsync(IReadOnlyList<AdminSkippedEntry> entries)
    {
        var ids = entries.Select(entry => entry.ItemId).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0 || profileName(plan.ProfileId) is not { } name)
            return;

        var report = await runner.RunAsync(
            new CleanupRunRequest(null, ids, CleanupElevationPolicy.PromptAllowed, false, Origin), CancellationToken.None);
        NotifyFreed(report, name);
    }

    /// <summary>The balloon of a run that freed something; a run that freed nothing stays quiet, so an hourly plan never nags.</summary>
    private void NotifyFreed(CleanupRunReport report, string name)
    {
        if (report.Outcome is not (CleanupRunOutcome.Completed or CleanupRunOutcome.CompletedWithSkips) || report.FreedBytes <= 0)
            return;

        context.Notify(
            Resources.Strings.Get("AutoCleanupDoneTitle"),
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Get("AutoCleanupDone"), name, ByteSize.Format(report.FreedBytes)));
    }

    /// <summary>The plan names a profile that is gone: one message per session, no run.</summary>
    private void ProfileGone()
    {
        context.Logging.Warn($"Cleanup plan {plan.Id}: the profile '{plan.ProfileId}' no longer exists, nothing was cleaned.");
        if (context.ClaimOnce("profile-gone:" + plan.Id))
            context.Notify(Resources.Strings.Get("AppTitle"), Resources.Strings.Get("AutoCleanupProfileGone"));
    }
}

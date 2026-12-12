using System.Globalization;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.Services.Formatting;
using UltimateUpdater.Services.Support;
using UltimateUpdater.ViewModels.Automation;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Services.Automation;

/// <summary>What the custom task jobs need to know about the user's own tasks; delegates so a test can stand in.</summary>
/// <param name="Find">The task by id, or null when it no longer exists.</param>
/// <param name="PinnedHash">The definition hash the account's protected config pins for the task (it may then run elevated without a prompt), or null.</param>
/// <param name="MarkMissing">Records that a timer names a task that is gone, so the settings can say so.</param>
internal sealed record CustomTaskSupport(
    Func<Guid, CustomCleanupTask?> Find,
    Func<Guid, string?> PinnedHash,
    Action<string> MarkMissing);

/// <summary>
/// One own task on its own timer: runs the task through the unattended cleanup runner, asking first or not as the timer
/// says, and tells what it did. It builds no path and deletes nothing itself; the executor keeps every rule. A task that
/// needs administrator rights runs by itself only through the background service and only while its definition still
/// matches the hash pinned in the protected config; otherwise it is left out and offered in the "admin parts skipped" window.
/// A task that no longer exists is never run, only flagged.
/// </summary>
internal sealed class CustomTaskJob(
    CustomTaskTimer timer,
    IHeadlessCleanupRunner runner,
    AutomaticRunContext context,
    CustomTaskSupport support) : IAutomationJob
{
    public string Id => "task-" + timer.TaskId;

    public AutomationSchedule Schedule => timer.Schedule;

    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        if (context.WorkIsRunning())
        {
            context.Logging.Info($"Own task {timer.TaskId}: another run is going on, it stays due.");
            return false;
        }

        using var background = BackgroundScope.Enter();

        if (!Guid.TryParse(timer.TaskId, out var taskId) || support.Find(taskId) is not { } task)
        {
            Missing();
            return true;
        }

        return timer.Mode == AutomationMode.Ask
            ? await AskFirstAsync(taskId, task, cancellationToken)
            : await RunAutomaticallyAsync(taskId, task, cancellationToken);
    }

    /// <summary>Ask mode: measures, asks, and runs only after "Run now" (the user is there, so a task with admin rights shows the usual Windows prompt).</summary>
    private async Task<bool> AskFirstAsync(Guid taskId, CustomCleanupTask task, CancellationToken cancellationToken)
    {
        var preview = await runner.PreviewCustomTaskAsync(taskId, cancellationToken);
        switch (preview.Outcome)
        {
            case CleanupRunOutcome.Busy:
                return false;
            case CleanupRunOutcome.ProfileNotFound:
                Missing();
                return true;
        }

        if (preview.RefusedReasonKey is not null)
        {
            NotifyRefused(task.Name, preview.RefusedReasonKey);
            return true;
        }

        if (preview.Outcome is not (CleanupRunOutcome.Completed or CleanupRunOutcome.CompletedWithSkips)
            || (preview.Files == 0 && !preview.MeasuredOnRun))
        {
            context.Logging.Info($"Own task {taskId}: nothing to ask about ({preview.Outcome}).");
            return true;
        }

        using var prompt = AutomationPromptViewModel.ForCustomTask(task.Name);
        switch (await context.Ask(prompt, cancellationToken))
        {
            case PromptChoice.Primary:
                context.Logging.Info($"Own task {taskId}: the user chose to run it now.");
                return Finish(
                    await runner.RunCustomTaskAsync(taskId, cancellationToken, false, CleanupElevationPolicy.PromptAllowed), task);

            case PromptChoice.OpenApp:
                context.Logging.Info($"Own task {taskId}: the user opened the app.");
                context.OpenApp();
                break;

            default:
                context.Logging.Info($"Own task {taskId}: not now, nothing was run.");
                break;
        }

        return true;
    }

    /// <summary>Automatic mode: runs with no window. A task with admin rights is offered in one window (the service route does not run own tasks yet, see <see cref="ServiceRunsOwnTasks"/>).</summary>
    private async Task<bool> RunAutomaticallyAsync(Guid taskId, CustomCleanupTask task, CancellationToken cancellationToken)
    {
        if (task.RunElevated && !MayRunElevatedByItself(taskId, task))
        {
            await OfferSkippedAsync(taskId, task, cancellationToken);
            return true;
        }

        var policy = task.RunElevated ? CleanupElevationPolicy.ServiceOnly : CleanupElevationPolicy.Never;
        var report = await runner.RunCustomTaskAsync(taskId, cancellationToken, true, policy);
        if (report.RefusedReasonKey == CleanupHeadlessRunner.AdminDeclinedReasonKey)
        {
            await OfferSkippedAsync(taskId, task, cancellationToken);
            return true;
        }

        return Finish(report, task);
    }

    /// <summary>
    /// Whether the helper the service starts runs an own task at all. It does not: the gate in that helper
    /// (<c>ViaServiceGate</c>) refuses the own-task job kind until a task's definition can be hashed again inside the
    /// helper, and the service itself runs no job content as SYSTEM. Sending the task anyway would only end as a failed
    /// run on every schedule tick instead of the one-window offer, so a task with admin rights is offered, never run
    /// unattended. Flip together with the gate.
    /// </summary>
    private static readonly bool ServiceRunsOwnTasks = false;

    /// <summary>True when the service may run this task unattended: the service wakes scheduled runs, runs own tasks, and the protected config pins exactly this definition. Any doubt is a no.</summary>
    private bool MayRunElevatedByItself(Guid taskId, CustomCleanupTask task)
    {
        if (!ServiceRunsOwnTasks)
        {
            context.Logging.Info($"Own task {taskId}: it needs admin rights and the helper started by the service does not run own tasks, so it is offered in one window.");
            return false;
        }

        if (context.Route() != BackgroundRoute.Service)
        {
            context.Logging.Info($"Own task {taskId}: it needs admin rights and there is no background service, so it is left out.");
            return false;
        }

        var pinned = support.PinnedHash(taskId);
        if (pinned is null || !string.Equals(pinned, CustomTaskDefinitionHash.Compute(task), StringComparison.Ordinal))
        {
            context.Logging.Info($"Own task {taskId}: it needs admin rights and its approval does not match the task as it is now, so it is left out.");
            return false;
        }

        return true;
    }

    /// <summary>Handles a finished run: stays due when busy, flags a task that vanished meanwhile, balloons what was done.</summary>
    private bool Finish(CustomTaskRunReport report, CustomCleanupTask task)
    {
        switch (report.Outcome)
        {
            case CleanupRunOutcome.Busy:
                return false;
            case CleanupRunOutcome.ProfileNotFound:
                Missing();
                return true;
        }

        if (report.RefusedReasonKey is { } reason)
            NotifyRefused(task.Name, reason);
        else if ((report.Outcome is CleanupRunOutcome.Completed or CleanupRunOutcome.CompletedWithSkips) && report.Files > 0)
            Notify(task.Name, SummaryOf(report));
        else
            context.Logging.Info($"Own task {report.TaskId}: nothing to report ({report.Outcome}).");

        return true;
    }

    private async Task OfferSkippedAsync(Guid taskId, CustomCleanupTask task, CancellationToken cancellationToken)
    {
        context.Logging.Info($"Own task {taskId}: needs admin rights and was left out, offering it in a window.");
        var entries = new List<AdminSkippedEntry> { new(task.Name, task.SourceFolder, Id, taskId.ToString()) };
        var grants = new Dictionary<string, Func<IReadOnlyList<AdminSkippedEntry>, Task>>(StringComparer.Ordinal)
        {
            [Id] = GrantAdminAsync,
        };

        await context.OfferAdminSkipped(entries, grants, cancellationToken);
    }

    /// <summary>
    /// The task source's answer to "Give admin rights now": the user is present, so exactly the tasks that were left out
    /// run, each with the usual Windows prompt for its own helper.
    /// </summary>
    internal async Task GrantAdminAsync(IReadOnlyList<AdminSkippedEntry> entries)
    {
        foreach (var id in entries.Select(entry => entry.ItemId).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            if (!Guid.TryParse(id, out var taskId) || support.Find(taskId) is not { } task)
                continue;

            Finish(await runner.RunCustomTaskAsync(taskId, CancellationToken.None, false, CleanupElevationPolicy.PromptAllowed), task);
        }
    }

    private static string SummaryOf(CustomTaskRunReport report) =>
        string.Format(
            CultureInfo.CurrentCulture, Resources.Strings.Get("CustomTaskDoneSummary"), report.Files, ByteSize.Format(report.Bytes));

    private void NotifyRefused(string name, string reasonKey) => Notify(name, Resources.Strings.Get(reasonKey));

    private void Notify(string name, string detail) =>
        context.Notify(
            Resources.Strings.Get("AppTitle"),
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Get("CustomTaskDone"), name, detail));

    /// <summary>The timer names a task that is gone: never run, only flagged so the settings can say so.</summary>
    private void Missing()
    {
        context.Logging.Warn($"Own task {timer.TaskId}: the task no longer exists, nothing was run.");
        support.MarkMissing(timer.TaskId);
    }
}

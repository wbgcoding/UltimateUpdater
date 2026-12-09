namespace UltimateUpdater.ViewModels.Settings;

/// <summary>
/// What the automation page needs from the running app and cannot own itself: the task sync, the background service
/// and its config writer, the stored last runs and the window that edits a cleanup profile. Every member is optional,
/// so a settings view model built without them (a test, a preview) still works and simply shows nothing of them.
/// </summary>
internal sealed class SettingsAutomationLinks
{
    /// <summary>Makes the Task Scheduler match the settings now (the background switch was flipped).</summary>
    public Func<Task>? SyncNow { get; init; }

    /// <summary>Why the last sync could not place a task, or null.</summary>
    public Func<string?>? LastError { get; init; }

    /// <summary>True while a change to the protected service config waits for the Windows prompt.</summary>
    public Func<bool>? ConfigPending { get; init; }

    /// <summary>Repeats the push of the service config (the "apply" button).</summary>
    public Func<Task>? PushConfig { get; init; }

    /// <summary>This copy is a per-machine install, so the service switch is offered.</summary>
    public Func<bool>? ServiceOffered { get; init; }

    /// <summary>The service is the active route right now.</summary>
    public Func<bool>? ServiceRouteActive { get; init; }

    /// <summary>Removes the service (one Windows prompt). False: it is still there.</summary>
    public Func<Task<bool>>? RemoveService { get; init; }

    /// <summary>Calls the action when the sync error or the pending flag changed; dispose to stop. The call may come from any thread.</summary>
    public Func<Action, IDisposable>? SubscribeStatus { get; init; }

    /// <summary>When a job (by its id: "scan", "update", "cleanup-{planId}", "task-{taskId}") last ran.</summary>
    public Func<string, DateTimeOffset?>? LastRun { get; init; }

    /// <summary>How often the startup guard switched a pinned entry off again, by pin key.</summary>
    public Func<string, int>? GuardCount { get; init; }
}

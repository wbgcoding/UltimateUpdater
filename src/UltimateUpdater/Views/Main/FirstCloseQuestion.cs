using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Views.Main;

/// <summary>
/// The one-time question on the first real close: keep the scheduled scans running in the background?
/// Pure logic, so the closing branch of the main window stays a thin caller and a test can drive it
/// without a window.
/// </summary>
internal static class FirstCloseQuestion
{
    /// <summary>The longest the answer "yes" waits for the background tasks to be written before the app exits.</summary>
    internal static readonly TimeSpan SyncCap = TimeSpan.FromSeconds(5);

    /// <summary>
    /// True when closing the window should first ask: the question was never answered, background tasks are
    /// off, a scan schedule exists, nobody is scripting the app, and the close would end the app (a close
    /// that only hides it to the tray keeps the schedule alive anyway).
    /// </summary>
    internal static bool ShouldAsk(AutomationSettings automation, bool unattended, bool hidesInstead) =>
        !automation.BackgroundQuestionAsked
        && !automation.BackgroundTasks
        && automation.ScanSchedule.Kind != ScheduleKind.Off
        && !unattended
        && !hidesInstead;

    /// <summary>
    /// Records the answer: asked is set for yes, no and a dismissed dialog (<c>null</c>), so the question never
    /// comes back; yes also turns the background tasks on and waits for <paramref name="sync"/>, at most
    /// <paramref name="cap"/> (default <see cref="SyncCap"/>), so the tasks exist before the process ends.
    /// </summary>
    internal static async Task ApplyAnswer(bool? yes, AutomationSettings automation, Func<Task> sync, TimeSpan? cap = null)
    {
        automation.BackgroundQuestionAsked = true;
        if (yes != true)
            return;

        automation.BackgroundTasks = true;
        var pending = sync();
        await Task.WhenAny(pending, Task.Delay(cap ?? SyncCap));
    }
}

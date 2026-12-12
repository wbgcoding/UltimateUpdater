using System.IO;
using System.Text.RegularExpressions;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// The one check for "this scheduled task is one of the app's own". The app creates only
/// <c>\UltimateUpdater &lt;Kind&gt; &lt;user SID&gt;</c> in the Task Scheduler root folder (see
/// <see cref="TaskSchedulerClient.TaskName"/>), so a task of another program that merely borrows the name in a
/// subfolder, or only carries the prefix, is not the app's and stays an ordinary, switchable startup entry.
/// </summary>
internal static partial class OwnTaskName
{
    // Kind is one of the background job ids (BackgroundLaunch) as TaskSchedulerClient.TaskName spells it.
    [GeneratedRegex(@"^\\UltimateUpdater (Scan|Update|StartupGuard|Cleanup-[a-z0-9-]{1,40}|Task-[a-z0-9-]{1,40}) S-1-[0-9]+(-[0-9]+)+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PathPattern();

    /// <summary>True when <paramref name="taskPath"/> (the full path with its leading backslash) has the app's own task shape.</summary>
    internal static bool Is(string? taskPath) => taskPath is { Length: > 0 and <= 200 } && PathPattern().IsMatch(taskPath);

    /// <summary>
    /// Like <see cref="Is(string?)"/>, and the task's first command must also be the app's own exe
    /// (<paramref name="ownExecutable"/>, normally <see cref="Environment.ProcessPath"/>), so a look-alike task that
    /// runs something else is never taken for the app's.
    /// </summary>
    internal static bool Is(string? taskPath, string? actionExecutable, string? ownExecutable)
    {
        if (!Is(taskPath) || string.IsNullOrWhiteSpace(actionExecutable) || string.IsNullOrWhiteSpace(ownExecutable))
            return false;

        try
        {
            return string.Equals(
                Path.GetFullPath(actionExecutable.Trim('"')), Path.GetFullPath(ownExecutable.Trim('"')), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}

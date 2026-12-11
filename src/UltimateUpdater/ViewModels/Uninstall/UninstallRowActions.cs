using System.Runtime.InteropServices;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// What the uninstaller's menus do to the outside world: open something through the shell launcher, put text on the
/// clipboard. One instance is shared by every row and the window's own list menu, so a test replaces the two
/// delegates in one place.
/// </summary>
internal sealed class UninstallRowActions(LoggingService logging)
{
    /// <summary>Hands an allowed URI to <see cref="UriLauncher.LaunchDetached"/>, which refuses anything else.</summary>
    internal Action<string> Launch { get; set; } = target => UriLauncher.LaunchDetached(target, logging);

    /// <summary>Opens a folder in Explorer through <see cref="UriLauncher.LaunchFolderDetached"/>, which refuses a path that is not a folder at that moment.</summary>
    internal Action<string> LaunchFolder { get; set; } = folder => UriLauncher.LaunchFolderDetached(folder, logging);

    internal Action<string> SetClipboardText { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>The plan for changing a program through its own setup window (the entry's ModifyPath under the planner's checks).</summary>
    internal Func<InstalledProgramEntry, UninstallPlan> PlanChange { get; set; } =
        entry => UninstallPlanner.PlanChange(entry, new FileSystemUninstallProbe());

    /// <summary>The plan for repairing an MSI package.</summary>
    internal Func<InstalledProgramEntry, UninstallPlan> PlanRepair { get; set; } = UninstallPlanner.PlanRepair;

    /// <summary>Starts a change or repair plan as the user; says whether the program started and how it ended. Never ends the program.</summary>
    internal Func<UninstallPlan, CancellationToken, Task<UninstallChangeResult>> RunChange { get; set; } =
        (plan, token) => UninstallChangeLauncher.RunAsync(plan, logging, token);

    /// <summary>Puts <paramref name="text"/> on the clipboard; false when another program holds it open at that moment.</summary>
    internal bool TryCopy(string text)
    {
        try
        {
            SetClipboardText(text);
            return true;
        }
        catch (ExternalException ex)
        {
            logging.Warn($"Uninstaller: the clipboard could not be written: {ex.Message}");
            return false;
        }
    }
}

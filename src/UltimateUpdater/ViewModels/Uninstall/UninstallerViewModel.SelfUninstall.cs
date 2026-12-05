using System.Diagnostics;
using System.IO;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// This app's own removal: the row of its own entry starts the uninstaller that sits beside the exe and closes the app.
/// It runs after every other ticked row, only when nothing else is working, never in an unattended session.
/// </summary>
public sealed partial class UninstallerViewModel
{
    /// <summary>True when nobody is there to click (a scripted launch). Replaced by tests; the default asks the app.</summary>
    public Func<bool> IsUnattendedSession { get; set; } = () => App.IsUnattended;

    /// <summary>What else is still working, as a sentence for the person; null when nothing is. Set by the main window's view model.</summary>
    public Func<string?> SelfUninstallBlocker { get; set; } = () => null;

    /// <summary>Asks before the app closes. Replaced by tests.</summary>
    public Func<bool> ConfirmSelfUninstall { get; set; } = () =>
        Dialogs.Confirm(LocalizationService.Instance["UninstallSelfConfirm"], string.Empty, LocalizationService.Instance["DialogOk"]);

    /// <summary>Says why the app's own removal did not start. Replaced by tests.</summary>
    public Action<string> NotifySelfUninstall { get; set; } = text => Dialogs.Warn(text);

    /// <summary>Starts the uninstaller at the given path and closes the app; false when it could not be started. Replaced by tests.</summary>
    public Func<string, bool> LaunchSelfUninstaller { get; set; } = StartUninstallerAndClose;

    private async Task SelfUninstallOnlyAsync(UninstallRowViewModel own)
    {
        _uiContext = SynchronizationContext.Current;
        await SelfUninstallAsync(own);
    }

    /// <summary>True when the uninstaller was started (the app is closing).</summary>
    private Task<bool> SelfUninstallAsync(UninstallRowViewModel own)
    {
        if (IsUnattendedSession())
        {
            _logging.Warn("Uninstaller: the app's own removal is not started in an unattended session.");
            return Task.FromResult(false);
        }

        if (SelfUninstallBlocker() is { Length: > 0 } running)
        {
            NotifySelfUninstall(running);
            return Task.FromResult(false);
        }

        var plan = own.Listing.Plan;
        if (plan.Method != UninstallMethod.SelfUninstall || !ConfirmSelfUninstall())
            return Task.FromResult(false);

        // The question can stay open for a while: work that started meanwhile still keeps the app from closing.
        if (SelfUninstallBlocker() is { Length: > 0 } startedMeanwhile)
        {
            NotifySelfUninstall(startedMeanwhile);
            return Task.FromResult(false);
        }

        _logging.Event(ActivityLog.Uninstall, ActivityLog.UninstallStarted(own.Entry.Kind, own.Entry.Name, elevated: false));
        if (LaunchSelfUninstaller(plan.Executable))
            return Task.FromResult(true);

        NotifySelfUninstall(LocalizationService.Instance["UninstallSelfFailed"]);
        return Task.FromResult(false);
    }

    private static bool StartUninstallerAndClose(string path)
    {
        // Looked at again right before the start: only the setup's own uninstaller beside the exe, with its data file.
        var expected = Path.Combine(AppContext.BaseDirectory, "unins000.exe");
        if (!string.Equals(Path.GetFullPath(path), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase)
            || !File.Exists(expected) || !File.Exists(Path.ChangeExtension(expected, ".dat")))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(expected) { UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return false;
        }

        if (Application.Current is App app)
            app.ExitForOwnUninstaller();
        else
            Application.Current?.Shutdown();
        return true;
    }
}

using UltimateUpdater.Services.SelfUpdate;

namespace UltimateUpdater;

public partial class App
{
    /// <summary>
    /// After an update the app tells the user once. A version newer than the one the settings last saw queues the
    /// "Updated to x.y.z" window; it opens when the main window first renders, so a start in the tray waits until
    /// the window is first shown.
    /// </summary>
    private static void ArrangeWhatsNew(MainWindow mainWindow, MainViewModel mainViewModel, SettingsService settings)
    {
        var from = WhatsNewGate.Evaluate(settings.Current.Ui, SelfUpdateService.CurrentVersion);
        settings.SaveDeferred();
        if (from is null || !WhatsNewGate.TryParse(SelfUpdateService.CurrentVersion, out var running))
            return;

        mainViewModel.QueueWhatsNew(from, running);
        EventHandler? onRendered = null;
        onRendered = (_, _) =>
        {
            mainWindow.ContentRendered -= onRendered;
            mainViewModel.ShowPendingWhatsNew();
        };
        mainWindow.ContentRendered += onRendered;
    }
}

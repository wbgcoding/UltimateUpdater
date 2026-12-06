namespace UltimateUpdater.ViewModels.Main;

// The "Updated to x.y.z" window after a self-update: queued at start, opened once the main window is on screen.
public partial class MainViewModel
{
    private (Version From, Version To)? _pendingWhatsNew;

    /// <summary>Remembers that the window is due; <see cref="ShowPendingWhatsNew"/> opens it.</summary>
    internal void QueueWhatsNew(Version from, Version to) => _pendingWhatsNew = (from, to);

    /// <summary>Opens the queued window, once. Called when the main window has been shown, so an app that started hidden in the tray waits until the window first appears.</summary>
    internal void ShowPendingWhatsNew()
    {
        if (_pendingWhatsNew is not var (from, to))
            return;

        _pendingWhatsNew = null;
        var viewModel = new WhatsNewViewModel(from, to, _logging);
        var window = new WhatsNewWindow(viewModel);

        // The card goes first so closing it hands activation back to the main window before the changelog opens.
        viewModel.ChangesRequested += changelog =>
        {
            window.Close();
            ShowOwned(new ChangelogWindow(changelog));
        };

        ShowOwned(window);
    }
}

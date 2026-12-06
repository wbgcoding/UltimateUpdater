using System.Windows;
using Wpf.Ui.Controls;

namespace UltimateUpdater.Views.Popups;

/// <summary>
/// The help: what the app does in a few paragraphs, the keyboard shortcuts of every window, and where to turn when something does not work. Unowned and not dismissed by a click elsewhere, since people read it beside the app; one instance, a second request brings it forward and opens the section of the asking window.
/// </summary>
public partial class HelpWindow : FluentWindow
{
    private readonly HelpViewModel _viewModel;

    /// <summary>The app's log, set once at startup; the manual link logs a launch failure there.</summary>
    internal static LoggingService? Logging { get; set; }

    public HelpWindow(HelpViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;
        DialogKeyboard.CloseOnEscape(this);
        Closed += (_, _) => viewModel.Dispose();
    }

    /// <summary>Opens the help on the shortcut section of <paramref name="topic"/>, or brings the open one forward and opens that section.</summary>
    public static HelpWindow ShowFor(HelpTopic topic)
    {
        var existing = Application.Current?.Windows.OfType<HelpWindow>().FirstOrDefault(window => window.IsLoaded);
        if (existing is not null)
        {
            existing._viewModel.Expand(topic);
            existing.ShortcutSectionsList.BringIntoView();
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            return existing;
        }

        var window = new HelpWindow(new HelpViewModel(topic, Logging ?? new LoggingService()));

        // Another window's section sits far down the page: start with the shortcut list in view.
        if (topic != HelpTopic.Main)
            window.Loaded += (_, _) => window.ShortcutSectionsList.BringIntoView();

        window.Show();
        return window;
    }
}

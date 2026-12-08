using System.Windows;
using UltimateUpdater.ViewModels.Automation;

namespace UltimateUpdater.Views.Automation;

/// <summary>
/// The small ask-first window of an automatic run, bottom right of the work area. It never takes focus, is topmost only
/// while it is on screen and is not dismissed by a click elsewhere: it waits for an answer, and closes itself after an
/// hour, which counts as "not now". Every way of closing it that is not a button counts as "not now".
/// </summary>
public partial class AutomationPromptWindow
{
    /// <summary>Gap to the screen's work area, in device independent pixels.</summary>
    internal const double EdgeMargin = 12;

    private readonly AutomationPromptViewModel _viewModel;
    private bool _closed;

    public AutomationPromptWindow(AutomationPromptViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        _viewModel = viewModel;
        DataContext = viewModel;
        DialogKeyboard.CloseOnEscape(this);
        DialogSizing.FitHeightToContent(this);

        // No "Open app" in the admin prompt: its button, the gap before it and its share of the row go away.
        if (!viewModel.ShowOpenApp)
        {
            OpenAppButton.Visibility = Visibility.Collapsed;
            OpenAppGap.Width = new GridLength(0);
            OpenAppColumn.Width = new GridLength(0);
        }

        Loaded += (_, _) => PlaceBottomRight();
        SizeChanged += (_, _) => PlaceBottomRight();
        Closing += (_, _) => viewModel.Dismiss();
        Closed += (_, _) =>
        {
            _closed = true;
            viewModel.Dispose();
        };

        // An answer from a button (or the timeout) closes the window; the window never decides anything itself.
        _ = viewModel.Result.ContinueWith(
            _ => Dispatcher.BeginInvoke(() =>
            {
                if (!_closed)
                    Close();
            }),
            TaskScheduler.Default);
    }

    /// <summary>Shows the window for <paramref name="viewModel"/> on the UI thread, whichever thread asks. Without a dispatcher the prompt is answered "not now".</summary>
    internal static void ShowPrompt(AutomationPromptViewModel viewModel)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            viewModel.Dismiss();
            return;
        }

        dispatcher.BeginInvoke(() => new AutomationPromptWindow(viewModel).Show());
    }

    private void PlaceBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - EdgeMargin;
        Top = area.Bottom - ActualHeight - EdgeMargin;
    }
}

using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;

namespace UltimateUpdater.Views.Popups;

/// <summary>
/// The countdown before the app restarts or shuts the PC down. Topmost and deliberately NOT dismissed on a click
/// elsewhere (<see cref="DismissOnDeactivate"/>): it must stay in view until the user decides or the time runs out.
/// Every way of closing it that is not "go ahead" counts as Cancel.
/// </summary>
public partial class PowerActionCountdownWindow
{
    /// <summary>Marks (seconds left) at which one screen-reader notification is raised, besides the one at opening.</summary>
    private static readonly int[] AnnounceAt = [60, 30, 10];

    private readonly PowerActionCountdownViewModel _viewModel;
    private int _announced = int.MaxValue;

    public PowerActionCountdownWindow(PowerActionCountdownViewModel viewModel)
    {
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        _viewModel = viewModel;
        DataContext = viewModel;
        DialogKeyboard.CloseOnEscape(this);
        DialogSizing.FitHeightToContent(this);

        viewModel.PropertyChanged += OnViewModelChanged;
        Loaded += (_, _) => Announce(viewModel.BodyText);
        Closing += (_, _) => viewModel.CancelCommand.Execute(null);
        Closed += (_, _) =>
        {
            viewModel.PropertyChanged -= OnViewModelChanged;
            viewModel.Dispose();
        };
    }

    /// <summary>Shows the window for <paramref name="viewModel"/> and completes once it has been answered: true = go ahead, false = cancelled or closed. Runs on the UI thread whichever thread asks.</summary>
    internal static Task<bool> ShowAsync(PowerActionCountdownViewModel viewModel, Window? owner)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            viewModel.Dispose();
            done.SetResult(false);
            return done.Task;
        }

        dispatcher.BeginInvoke(() =>
        {
            var window = new PowerActionCountdownWindow(viewModel);
            if (owner is { IsLoaded: true })
                window.Owner = owner;

            void OnFinished(bool go)
            {
                viewModel.Finished -= OnFinished;
                done.TrySetResult(go);
                window.Dispatcher.BeginInvoke(() =>
                {
                    if (window.IsLoaded)
                        window.Close();
                });
            }

            viewModel.Finished += OnFinished;

            // An answer that came before the subscription (it would be lost, the window never closes) completes the request at once.
            if (viewModel.Outcome is { } answered)
            {
                OnFinished(answered);
                return;
            }

            // The clock starts when the window is on screen, so a busy UI thread never shortens what the user sees.
            window.Loaded += (_, _) => viewModel.Start();
            PowerActionPrompt.NoteOpenWindow(window);
            window.Show();
        });

        return done.Task;
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        var left = (int)Math.Ceiling(_viewModel.Remaining.TotalSeconds);
        foreach (var mark in AnnounceAt)
        {
            if (left <= mark && _announced > mark)
            {
                _announced = mark;
                Dispatcher.BeginInvoke(() => Announce(_viewModel.BodyText));
                break;
            }
        }
    }

    /// <summary>One UI Automation notification, so a screen reader speaks the sentence at a few marks instead of on every tick.</summary>
    private void Announce(string text)
    {
        if (!IsLoaded || ElementPeer() is not { } peer)
            return;

        peer.RaiseNotificationEvent(
            AutomationNotificationKind.ActionCompleted,
            AutomationNotificationProcessing.ImportantMostRecent,
            text,
            "PowerActionCountdown");
    }

    private AutomationPeer? ElementPeer() => UIElementAutomationPeer.FromElement(CountdownText) ?? UIElementAutomationPeer.CreatePeerForElement(CountdownText);
}

using System.ComponentModel;
using System.Windows;

namespace UltimateUpdater.Views.Uninstall;

/// <summary>
/// The window of an uninstall run: each program's state while the removals go, the result when they end, and the
/// leftover step after them. Unowned and independent like the uninstaller window. It only shows: closing it never
/// stops the run, and a run started later (or the "Show progress" button) brings it back bound to the same state.
/// </summary>
public partial class UninstallProgressWindow
{
    public UninstallProgressWindow(UninstallProgressViewModel viewModel)
    {
        Source = viewModel.Owner;
        InitializeComponent();
        WindowBackdropType = ThemeService.ActiveBackdrop;
        DataContext = viewModel;

        // A new run on the same uninstaller replaces its progress object: the open window follows it.
        void OnSourceChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(UninstallerViewModel.Progress) && Source.Progress is { } current)
                Dispatcher.InvokeAsync(() => DataContext = current);
        }

        void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => (DataContext as UninstallProgressViewModel)?.RefreshText();

        void OnAnnouncement(string text, bool important) => Announcer.Announce(this, text, important);

        // The search's clock: the elapsed time moves once a second while it runs.
        var clock = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => (DataContext as UninstallProgressViewModel)?.TickElapsed();

        // Hooked up only once the window shows, so an instance that is built but never shown holds nothing.
        Loaded += (_, _) =>
        {
            clock.Start();
            Source.PropertyChanged += OnSourceChanged;
            Source.Announcement += OnAnnouncement;
            LocalizationService.Instance.PropertyChanged += OnLanguageChanged;
        };
        Closed += (_, _) =>
        {
            clock.Stop();
            Source.PropertyChanged -= OnSourceChanged;
            Source.Announcement -= OnAnnouncement;
            LocalizationService.Instance.PropertyChanged -= OnLanguageChanged;
        };

        DialogKeyboard.CloseOnEscape(this);
    }

    /// <summary>The uninstaller whose run this window shows; a window of another uninstaller is replaced, not raised.</summary>
    internal UninstallerViewModel Source { get; }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}

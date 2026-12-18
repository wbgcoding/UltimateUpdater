using System.Windows.Threading;
using Wpf.Ui.Appearance;

namespace UltimateUpdater.Views.Cleanup;

// The brand marks of the browser tiles are painted from theme colours resolved in code, so a theme switch has to tell them.
public partial class CleanupWindow
{
    /// <summary>Re-reads the tiles' hand-resolved brushes after every theme switch, for as long as the window is open.</summary>
    private void HookThemeBrushes(CleanupViewModel viewModel)
    {
        void OnThemeChanged(ApplicationTheme theme, System.Windows.Media.Color accent) =>
            // Later than the switch itself: the app's own surface overrides land right after WPF-UI's event, and the tile wash is composed over them.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (!_closed)
                    viewModel.RefreshThemeBrushes();
            });

        ApplicationThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ApplicationThemeManager.Changed -= OnThemeChanged;
    }
}

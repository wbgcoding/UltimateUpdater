using System.Windows;

namespace UltimateUpdater.Views.Cleanup;

public partial class CleanupWindow
{
    private void OnShowLargeItems(object sender, RoutedEventArgs e) => ShowLargeItemsWindow();

    /// <summary>One "What else is big?" window per cleanup window: a second request brings the open one forward.</summary>
    internal void ShowLargeItemsWindow()
    {
        var existing = OwnedWindows.OfType<LargeItemsWindow>().FirstOrDefault();
        if (existing is not null)
        {
            existing.Activate();
            return;
        }

        var viewModel = new LargeItemsViewModel(_viewModel.Logging);
        viewModel.UseRealActions();
        new LargeItemsWindow(viewModel, _viewModel.Settings) { Owner = this }.Show();
    }
}

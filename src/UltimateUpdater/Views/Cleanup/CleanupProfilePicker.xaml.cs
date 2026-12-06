using System.Windows;
using UltimateUpdater.ViewModels.Cleanup;

namespace UltimateUpdater.Views.Cleanup;

/// <summary>The profile picker of the cleanup toolbar: see the XAML for what shows when. All behaviour lives in <see cref="CleanupViewModel"/>; this only hands a row's x to its delete command.</summary>
public partial class CleanupProfilePicker
{
    public CleanupProfilePicker() => InitializeComponent();

    private void OnDeleteProfile(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not CleanupProfileOption option || DataContext is not CleanupViewModel viewModel)
            return;

        // Closed first: the question is a modal window and must not open under a dropdown that stays up.
        CleanupProfileBox.IsDropDownOpen = false;
        viewModel.DeleteProfileCommand.Execute(option);
    }
}

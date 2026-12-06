using System.Windows.Input;

namespace UltimateUpdater.Views.Main;

public partial class MainToolbar
{
    public MainToolbar()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Esc in the search box: with text in it, clears the search and keeps the focus there; with an empty box,
    /// hands the focus to the table so the keyboard can carry on with the rows.
    /// </summary>
    private void OnSearchPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Escape || DataContext is not MainViewModel viewModel)
            return;

        if (!string.IsNullOrEmpty(SearchBox.Text))
            viewModel.SearchQuery = "";
        else
            (System.Windows.Window.GetWindow(this) as MainWindow)?.TryFocusTable();

        e.Handled = true;
    }
}

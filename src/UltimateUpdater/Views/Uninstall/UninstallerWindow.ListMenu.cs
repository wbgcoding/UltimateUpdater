using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using UltimateUpdater.Services.Uninstall;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace UltimateUpdater.Views.Uninstall;

public partial class UninstallerWindow
{
    private void OnListMenuButtonClick(object sender, RoutedEventArgs e) =>
        ColumnChooser.ShowMenu(ListMenuButton, BuildListMenu);

    private ContextMenu BuildListMenu()
    {
        var loc = _viewModel.Loc;
        var menu = new ContextMenu { Style = (Style)FindResource("RowContextMenu") };
        menu.Items.Add(new MenuItem { Header = loc["UninstallerListCopy"], Command = _viewModel.CopyListCommand });
        menu.Items.Add(new MenuItem { Header = loc["UninstallerListCsv"], Command = _viewModel.ExportCsvCommand });
        return menu;
    }

    /// <summary>The save dialog of "Save as CSV"; null when the person cancels.</summary>
    private string? PickCsvPath()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = _viewModel.Loc["UninstallerListCsv"],
            Filter = "CSV (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = ProgramListExport.DefaultFileName(DateOnly.FromDateTime(DateTime.Today)),
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}

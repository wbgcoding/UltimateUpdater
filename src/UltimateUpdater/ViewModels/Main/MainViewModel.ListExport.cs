using System.IO;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.Main;

// Copy or save the table as it is on screen (the footer menu's "Copy list" and "Save as CSV").
public partial class MainViewModel
{
    /// <summary>Test seam: the clipboard write, replaced by a test that needs it to throw or to stay off the real clipboard.</summary>
    internal Action<string> SetListClipboardText { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>Test seam: asks where to save the CSV and returns the path, or null when the user cancelled.</summary>
    internal Func<string, string?> PickCsvPath { get; set; } = DefaultPickCsvPath;

    /// <summary>The rows the filter shows, in table order, then the compact block of open-it-yourself rows.</summary>
    internal List<UpdateRowViewModel> ListRowsOnScreen() =>
        [.. VisibleRows, .. ManualOnlyView.Cast<UpdateRowViewModel>()];

    [RelayCommand]
    private void CopyList()
    {
        try
        {
            SetListClipboardText(UpdateListExport.ToText(ListRowsOnScreen()));
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Another program can hold the clipboard open: say so, or the entry looks dead.
            Dialogs.Warn(Loc["HistoryCopyFailed"]);
        }
    }

    [RelayCommand]
    private void ExportCsv()
    {
        var rows = ListRowsOnScreen();
        var defaultName = $"updates-{DateTime.Now:yyyy-MM-dd}.csv";
        var path = PickCsvPath(defaultName);
        if (string.IsNullOrEmpty(path))
            return;

        try
        {
            File.WriteAllBytes(path, UpdateListExport.ToCsvBytes(rows));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Dialogs.Warn(string.Format(Loc["ExportCsvFailed"], ex.Message));
            return;
        }

        Dialogs.Info(string.Format(Loc["ExportCsvDone"], UpdateListExport.RowCount(rows)));
    }

    private static string? DefaultPickCsvPath(string defaultName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultName,
            DefaultExt = ".csv",
            Filter = "CSV (*.csv)|*.csv",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

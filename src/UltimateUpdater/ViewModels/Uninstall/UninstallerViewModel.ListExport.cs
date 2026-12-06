using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>Copy the shown programs as text, or save them as a CSV file: the rows of the active tab after the filters, in the shown order.</summary>
public sealed partial class UninstallerViewModel
{
    private CancellationTokenSource? _listNoteCts;

    /// <summary>Asks the person where to save the CSV; null when they cancel. The window sets it to a save dialog.</summary>
    internal Func<string?> PickCsvPath { get; set; } = () => null;

    /// <summary>The one-line result of the last copy or save, shown in the status line for a few seconds.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(HasStatusText))]
    private string listNote = string.Empty;

    private List<ProgramListItem> ShownPrograms() =>
        ActiveSection.Rows.Select(row => ProgramListItem.From(row.Entry, row.LastUsedUtc)).ToList();

    [RelayCommand]
    private void CopyList()
    {
        var items = ShownPrograms();
        if (items.Count == 0)
            return;

        ShowListNote(RowActions.TryCopy(ProgramListExport.BuildText(items))
            ? string.Format(Loc["UninstallerListCopied"], items.Count)
            : Loc["UninstallerListCopyFailed"]);
    }

    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        var items = ShownPrograms();
        if (items.Count == 0 || PickCsvPath() is not { Length: > 0 } path)
            return;

        try
        {
            // UTF-8 with a byte order mark, so a spreadsheet reads umlauts and accents right.
            await File.WriteAllTextAsync(path, ProgramListExport.BuildCsv(items), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            ShowListNote(string.Format(Loc["UninstallerListSaved"], items.Count));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging.Warn($"Uninstaller: the list could not be saved: {ex.Message}");
            ShowListNote(Loc["UninstallerListSaveFailed"]);
        }
    }

    private void ShowListNote(string text)
    {
        _listNoteCts?.Cancel();
        ListNote = text;
        var cts = _listNoteCts = new CancellationTokenSource();
        var post = PostToUi ?? DispatcherPost();
        _ = Task.Delay(HighlightTime, cts.Token).ContinueWith(
            _ => post(() => ListNote = string.Empty),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion,
            TaskScheduler.Default);
    }
}

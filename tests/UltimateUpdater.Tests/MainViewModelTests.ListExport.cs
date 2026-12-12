using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void Text_export_lists_only_visible_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = FiveRows();
            viewModel.SearchQuery = "b";

            var copied = "";
            viewModel.SetListClipboardText = text => copied = text;
            viewModel.CopyListCommand.Execute(null);

            Assert.Equal("Bravo\t1.0\t2.0\tnpm", copied);
            Assert.DoesNotContain("Alpha", copied);
        });
    }

    [Fact]
    public void Csv_export_writes_the_visible_rows_and_reports_the_count()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = FiveRows();
            viewModel.SearchQuery = "Echo";
            var path = Path.Combine(Path.GetTempPath(), $"uu-export-{Guid.NewGuid():N}.csv");
            string? asked = null;
            viewModel.PickCsvPath = name => { asked = name; return path; };
            var infos = new List<string>();
            var before = Dialogs.InfoObserverForTests;
            Dialogs.InfoObserverForTests = infos.Add;
            App.ForceAttendedForTest = true;
            try
            {
                viewModel.ExportCsvCommand.Execute(null);

                Assert.Matches(@"^updates-\d{4}-\d{2}-\d{2}\.csv$", asked);
                var lines = File.ReadAllText(path).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                Assert.Equal(2, lines.Length);
                Assert.StartsWith(string.Join(CsvWriter.CurrentSeparator(), "Echo", "e", "1.0", "2.0", "npm"), lines[1]);
                Assert.Equal(["Saved 1 rows."], infos);
            }
            finally
            {
                App.ForceAttendedForTest = false;
                Dialogs.InfoObserverForTests = before;
                File.Delete(path);
            }
        });
    }

    [Fact]
    public void A_busy_clipboard_does_not_break_the_list_copy()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = FiveRows();
            viewModel.SetListClipboardText = _ => throw new System.Runtime.InteropServices.COMException("busy", unchecked((int)0x800401D0));
            var warnings = new List<string>();
            var before = Dialogs.WarnObserverForTests;
            Dialogs.WarnObserverForTests = warnings.Add;
            App.ForceAttendedForTest = true;
            try
            {
                viewModel.CopyListCommand.Execute(null);
                Assert.Equal([viewModel.Loc["HistoryCopyFailed"]], warnings);
            }
            finally
            {
                App.ForceAttendedForTest = false;
                Dialogs.WarnObserverForTests = before;
            }
        });
    }
}

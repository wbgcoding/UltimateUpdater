using System.Globalization;
using System.Text;
using UltimateUpdater.Services.Formatting;
using UltimateUpdater.ViewModels.Main;

namespace UltimateUpdater.Services.App;

/// <summary>
/// The update table as text: tab separated lines for a paste into a chat or a spreadsheet, and CSV for a file.
/// Pure and without a clipboard or a dialog, so it is testable on its own. A row's children (a launcher's
/// games) follow their parent.
/// </summary>
public static class UpdateListExport
{
    private static readonly string[] CsvHeader = ["Name", "Id", "Installed", "Available", "Source", "Category", "Critical"];

    /// <summary>One line per row: name, installed, available, source, tab separated. Tabs and line breaks inside a cell become spaces, a cell starting like a formula gets an apostrophe.</summary>
    public static string ToText(IEnumerable<UpdateRowViewModel> rows) =>
        string.Join("\r\n", Flatten(rows).Select(row => string.Join('\t',
            Plain(row.Name), Plain(row.InstalledVersion), Plain(row.AvailableVersion), Plain(row.SourceDisplay))));

    /// <summary>
    /// CSV with a header line and CRLF line ends, written by the shared <see cref="CsvWriter"/>: cells that a spreadsheet would run
    /// as a formula are defused, and the separator is the list separator of the current culture (';' in German) unless one is given.
    /// Numbers and flags use the invariant culture.
    /// </summary>
    public static string ToCsv(IEnumerable<UpdateRowViewModel> rows, string? separator = null) =>
        CsvWriter.Document(CsvHeader, Flatten(rows).Select(row => new[]
        {
            row.Name,
            row.PackageId,
            row.InstalledVersion,
            row.AvailableVersion,
            row.SourceDisplay,
            row.Item.Category.ToString(),
            row.IsCritical.ToString(CultureInfo.InvariantCulture).ToLowerInvariant(),
        }), separator);

    /// <summary>The CSV as file bytes: UTF-8 with a byte order mark, which is what makes Excel read umlauts right.</summary>
    public static byte[] ToCsvBytes(IEnumerable<UpdateRowViewModel> rows)
    {
        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var body = encoding.GetBytes(ToCsv(rows));
        return [.. encoding.GetPreamble(), .. body];
    }

    /// <summary>The number of data lines, the same rows <see cref="ToCsv"/> writes.</summary>
    public static int RowCount(IEnumerable<UpdateRowViewModel> rows) => Flatten(rows).Count();

    private static IEnumerable<UpdateRowViewModel> Flatten(IEnumerable<UpdateRowViewModel> rows)
    {
        foreach (var row in rows)
        {
            yield return row;
            foreach (var child in row.Children)
                yield return child;
        }
    }

    /// <summary>A text cell: tabs and line breaks become spaces, a start like a formula is defused for a paste into a spreadsheet.</summary>
    internal static string Plain(string? value) =>
        CsvWriter.DefuseFormula((value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '));
}

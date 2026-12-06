using System.Globalization;
using System.Text;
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

    /// <summary>One line per row: name, installed, available, source, tab separated. Tabs and line breaks inside a cell become spaces.</summary>
    public static string ToText(IEnumerable<UpdateRowViewModel> rows) =>
        string.Join("\r\n", Flatten(rows).Select(row => string.Join('\t',
            Plain(row.Name), Plain(row.InstalledVersion), Plain(row.AvailableVersion), Plain(row.SourceDisplay))));

    /// <summary>RFC 4180 CSV with a header line and CRLF line ends. Numbers and flags use the invariant culture; cells that a spreadsheet would run as a formula are defused.</summary>
    public static string ToCsv(IEnumerable<UpdateRowViewModel> rows)
    {
        var builder = new StringBuilder();
        builder.Append(string.Join(',', CsvHeader)).Append("\r\n");
        foreach (var row in Flatten(rows))
        {
            builder.Append(string.Join(',',
                Cell(row.Name),
                Cell(row.PackageId),
                Cell(row.InstalledVersion),
                Cell(row.AvailableVersion),
                Cell(row.SourceDisplay),
                Cell(row.Item.Category.ToString()),
                Cell(row.IsCritical.ToString(CultureInfo.InvariantCulture).ToLowerInvariant())));
            builder.Append("\r\n");
        }

        return builder.ToString();
    }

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

    private static string Plain(string? value) =>
        (value ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>A CSV cell: a leading = + - @ (or a control character that starts a formula in some programs) gets a quote in front so it stays text; commas, quotes and line breaks force quoting.</summary>
    private static string Cell(string? value)
    {
        var text = value ?? "";
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            text = "'" + text;

        return text.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }
}

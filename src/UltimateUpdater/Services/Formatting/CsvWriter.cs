using System.Globalization;
using System.Text;

namespace UltimateUpdater.Services.Formatting;

/// <summary>
/// Writes comma separated text a spreadsheet opens safely. A field that starts like a formula (<c>=</c>, <c>+</c>,
/// <c>-</c>, <c>@</c>, a tab or a carriage return), or has such a segment after a ',' or ';', gets an apostrophe
/// before it, so program names from the registry can never run as a formula; a field with a separator, a quote or a line break is quoted.
/// The separator is the list separator of the current culture, because a spreadsheet splits a double clicked file on it; a caller may pin one.
/// </summary>
public static class CsvWriter
{
    private const string LineEnd = "\r\n";

    /// <summary>The field separator of the current culture (';' in German, ',' in English), a comma when the culture names none.</summary>
    public static string CurrentSeparator()
    {
        var separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator;
        return string.IsNullOrEmpty(separator) ? "," : separator;
    }

    /// <summary>One line, without the line end. No <paramref name="separator"/> = the one of the current culture.</summary>
    public static string Row(IEnumerable<string?> fields, string? separator = null)
    {
        var sep = separator ?? CurrentSeparator();
        return string.Join(sep, fields.Select(field => Field(field, sep)));
    }

    /// <summary>The header and every row as one document, each line ended with CR LF.</summary>
    public static string Document(IEnumerable<string> header, IEnumerable<IEnumerable<string?>> rows, string? separator = null)
    {
        var sep = separator ?? CurrentSeparator();
        var text = new StringBuilder();
        text.Append(Row(header, sep)).Append(LineEnd);
        foreach (var row in rows)
            text.Append(Row(row, sep)).Append(LineEnd);

        return text.ToString();
    }

    /// <summary>
    /// For a cell of plain text a spreadsheet may receive on a paste: a value starting like a formula gets an apostrophe
    /// in front so it stays text. Only the start is guarded, the text is otherwise left as it is.
    /// </summary>
    public static string DefuseFormula(string? value)
    {
        var text = value ?? string.Empty;
        return text.Length > 0 && StartsFormula(text[0]) ? "'" + text : text;
    }

    internal static string Field(string? value, string? separator = null)
    {
        var text = Neutralise(value ?? string.Empty);
        var needsQuotes = text.IndexOfAny([',', ';', '"', '\r', '\n']) >= 0
            || (!string.IsNullOrEmpty(separator) && text.Contains(separator, StringComparison.Ordinal));
        return needsQuotes
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }

    private static bool StartsFormula(char c) => c is '=' or '+' or '-' or '@' or '\t' or '\r';

    /// <summary>
    /// Puts an apostrophe before every place a spreadsheet could start a formula: the field start, and the start
    /// of each segment after a ',' or ';' (skipping spaces and quotes). Excel in a ';' locale splits a double
    /// clicked file on ';', so a quoted field is not one cell there and a later segment would run as a formula.
    /// </summary>
    private static string Neutralise(string text)
    {
        var result = new StringBuilder(text.Length + 4);
        var atStart = true;
        foreach (var c in text)
        {
            if (atStart && StartsFormula(c))
                result.Append('\'');

            result.Append(c);
            if (c is ',' or ';')
                atStart = true;
            else if (c is not (' ' or '"'))
                atStart = false;
        }

        return result.ToString();
    }
}

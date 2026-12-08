using System.Text;

namespace UltimateUpdater.Services.Formatting;

/// <summary>
/// Writes comma separated text a spreadsheet opens safely. A field that starts like a formula (<c>=</c>, <c>+</c>,
/// <c>-</c>, <c>@</c>, a tab or a carriage return), or has such a segment after a ',' or ';', gets an apostrophe
/// before it, so program names from the registry can never run as a formula; a field with a separator, a quote or a line break is quoted.
/// </summary>
public static class CsvWriter
{
    private const string LineEnd = "\r\n";

    /// <summary>One line, without the line end.</summary>
    public static string Row(IEnumerable<string> fields) => string.Join(',', fields.Select(Field));

    /// <summary>The header and every row as one document, each line ended with CR LF.</summary>
    public static string Document(IEnumerable<string> header, IEnumerable<IEnumerable<string>> rows)
    {
        var text = new StringBuilder();
        text.Append(Row(header)).Append(LineEnd);
        foreach (var row in rows)
            text.Append(Row(row)).Append(LineEnd);

        return text.ToString();
    }

    internal static string Field(string? value)
    {
        var text = Neutralise(value ?? string.Empty);
        return text.IndexOfAny([',', ';', '"', '\r', '\n']) >= 0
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

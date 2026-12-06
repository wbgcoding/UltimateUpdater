using System.Text;

namespace UltimateUpdater.Services.Formatting;

/// <summary>
/// Writes comma separated text a spreadsheet opens safely. A field that starts like a formula (<c>=</c>, <c>+</c>,
/// <c>-</c>, <c>@</c>, a tab or a carriage return) gets a leading apostrophe, so program names from the registry
/// can never run as a formula; a field with a separator, a quote or a line break is quoted.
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
        var text = value ?? string.Empty;
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            text = "'" + text;

        return text.IndexOfAny([',', ';', '"', '\r', '\n']) >= 0
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
    }
}

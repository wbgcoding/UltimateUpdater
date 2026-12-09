namespace UltimateUpdater.Services.Cli;

/// <summary>Small text helpers for the command line's output lines.</summary>
internal static class CliText
{
    /// <summary>The longest detail text a line carries.</summary>
    public const int MaxDetailLength = 300;

    /// <summary>
    /// The first non-empty line of <paramref name="text"/>, trimmed and cut to <paramref name="maxLength"/>. A tool's own
    /// message can run to pages; one line is what a script or a reader wants, the rest is in the log.
    /// </summary>
    public static string OneLine(string? text, int maxLength = MaxDetailLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var line = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault(l => l.Length > 0) ?? string.Empty;
        return line.Length > maxLength ? line[..maxLength].TrimEnd() + "..." : line;
    }

    /// <summary>
    /// One value for a line: <see cref="OneLine"/> with every control and line separator character turned into a space,
    /// so a name or version from a package manager can never break the column layout or start a second line.
    /// </summary>
    public static string Field(string? text)
    {
        var line = OneLine(text);
        if (line.Length == 0)
            return line;

        return string.Create(line.Length, line, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = char.IsControl(source[i]) || source[i] is '\u2028' or '\u2029' ? ' ' : source[i];
        });
    }
}

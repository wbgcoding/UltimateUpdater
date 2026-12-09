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
}

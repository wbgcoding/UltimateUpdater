using System.Globalization;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.Services.Uninstall;

/// <summary>
/// The programs the uninstaller shows, as text for the clipboard or as a CSV file. Only what the table itself shows
/// leaves the app: never an uninstall command, an install folder or a registry key.
/// </summary>
public static class ProgramListExport
{
    internal static readonly string[] CsvHeader =
        ["Name", "Publisher", "Version", "Size (bytes)", "Installed", "Last used", "Kind", "Winget id"];

    /// <summary>The suggested file name of the CSV, for example programs-2026-12-06.csv.</summary>
    public static string DefaultFileName(DateOnly today) =>
        $"programs-{today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.csv";

    /// <summary>One line per program: <c>Name (Version), Publisher</c>, leaving out the parts the entry lacks.</summary>
    public static string BuildText(IEnumerable<ProgramListItem> items) =>
        string.Join(Environment.NewLine, items.Select(Line));

    private static string Line(ProgramListItem item)
    {
        var name = Plain(item.Name);
        var version = Plain(item.Version);
        var publisher = Plain(item.Publisher);
        var line = string.IsNullOrWhiteSpace(version) ? name : $"{name} ({version})";
        line = string.IsNullOrWhiteSpace(publisher) ? line : $"{line}, {publisher}";

        // Pasted into a spreadsheet cell, a line starting like a formula would run as one.
        return line.Length > 0 && line[0] is '=' or '+' or '-' or '@' ? "'" + line : line;
    }

    /// <summary>
    /// A registry text as one plain stretch: every control character (tab, line break, ...) becomes a space and the
    /// ends are trimmed. A tab or line break inside a name would otherwise start a new spreadsheet cell or line on paste,
    /// and that new cell could begin like a formula.
    /// </summary>
    private static string Plain(string text) =>
        string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)).Trim();

    /// <summary>The CSV: a header row and one row per program, dates as ISO (yyyy-MM-dd) so a spreadsheet sorts them in any language.</summary>
    public static string BuildCsv(IEnumerable<ProgramListItem> items) =>
        CsvWriter.Document(CsvHeader, items.Select(item => new[]
        {
            item.Name,
            item.Publisher,
            item.Version,
            item.SizeBytes is { } size ? size.ToString(CultureInfo.InvariantCulture) : string.Empty,
            item.InstalledOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
            item.LastUsedOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? string.Empty,
            item.Kind.ToString(),
            item.WingetId,
        }));
}

/// <summary>What one exported program carries. Built from a row, so nothing else of the entry can slip into a file.</summary>
public sealed record ProgramListItem(
    string Name, string Publisher, string Version, long? SizeBytes, DateOnly? InstalledOn, DateOnly? LastUsedOn,
    UninstallEntryKind Kind, string WingetId)
{
    /// <summary>Takes the shown fields of an entry; its commands, folder and registry key are not copied.</summary>
    public static ProgramListItem From(InstalledProgramEntry entry, DateTime? lastUsedUtc) => new(
        entry.Name, entry.Publisher, entry.Version, entry.SizeBytes, entry.InstallDate,
        lastUsedUtc is { } used ? DateOnly.FromDateTime(used.ToLocalTime()) : null,
        entry.Kind, entry.WingetId ?? string.Empty);
}

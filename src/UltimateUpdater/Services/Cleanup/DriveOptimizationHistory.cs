using System.IO;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// When Windows last optimised a drive, read from the Application event log (provider
/// <c>Microsoft-Windows-Defrag</c>, event 258, "the storage optimizer successfully completed ... on (C:)").
/// A plain read of a public log: no elevation, nothing written. The message wording follows the display
/// language of Windows, so the drive is taken from the "(X:)" part only, which every language keeps.
/// </summary>
internal static partial class DriveOptimizationHistory
{
    /// <summary>A run newer than this makes an optimise row "not needed right now".</summary>
    internal static readonly TimeSpan RecentWindow = TimeSpan.FromDays(7);

    /// <summary>How many of the newest events are looked at: enough for every drive of a normal PC.</summary>
    internal const int MaxRecords = 200;

    private const string Query = "*[System[Provider[@Name='Microsoft-Windows-Defrag'] and (EventID=258)]]";

    /// <summary>The reader the cleanup window uses; a test replaces it so no test reads the machine's event log.</summary>
    internal static Func<char, DateTime?> Reader { get; set; } = LastOptimized;

    /// <summary>The local time of the newest successful optimisation of the drive, or null when none is found or the log cannot be read.</summary>
    internal static DateTime? LastOptimized(char driveLetter)
    {
        try
        {
            var query = new EventLogQuery("Application", PathType.LogName, Query) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            var records = new List<(DateTime Time, string Text)>();

            for (var i = 0; i < MaxRecords; i++)
            {
                using var record = reader.ReadEvent();
                if (record is null)
                    break;

                if (record.TimeCreated is not { } time)
                    continue;

                records.Add((time, RecordText(record)));
            }

            return Newest(records, driveLetter);
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    /// <summary>The message plus every data value of the event, so a drive named in either place is found.</summary>
    private static string RecordText(EventRecord record)
    {
        string message;
        try
        {
            message = record.FormatDescription() ?? string.Empty;
        }
        catch (EventLogException)
        {
            message = string.Empty;
        }

        try
        {
            return message + "\n" + DataText(record.ToXml());
        }
        catch (EventLogException)
        {
            return message;
        }
    }

    /// <summary>Newest time among the records whose text names the drive; null when none does.</summary>
    internal static DateTime? Newest(IEnumerable<(DateTime Time, string Text)> records, char driveLetter)
    {
        DateTime? best = null;
        foreach (var (time, text) in records)
        {
            if (DriveOf(text) is not { } letter || char.ToUpperInvariant(letter) != char.ToUpperInvariant(driveLetter))
                continue;

            if (best is null || time > best)
                best = time;
        }

        return best;
    }

    /// <summary>The drive an event names, read from its "(C:)" part only (the surrounding words are localised); null when it names none.</summary>
    internal static char? DriveOf(string text)
    {
        var match = DrivePattern().Match(text);
        return match.Success ? match.Groups[1].Value[0] : null;
    }

    /// <summary>Time and text of one event given as XML (the shape <see cref="EventRecord.ToXml"/> returns); null when it carries no time.</summary>
    internal static (DateTime Time, string Text)? ParseEventXml(string xml)
    {
        try
        {
            var document = XDocument.Parse(xml);
            var stamp = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "TimeCreated")?.Attribute("SystemTime")?.Value;
            if (stamp is null
                || !DateTime.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
                return null;

            return (utc.ToLocalTime(), DataText(xml));
        }
        catch (System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>All values below EventData and UserData, joined; empty for XML that cannot be read.</summary>
    private static string DataText(string xml)
    {
        try
        {
            var document = XDocument.Parse(xml);
            var parts = document.Descendants()
                .Where(e => e.Name.LocalName is "Data" or "Message" or "Param1" or "Param2" or "Param3")
                .Select(e => e.Value)
                .Where(v => v.Length > 0);
            return string.Join("\n", parts);
        }
        catch (System.Xml.XmlException)
        {
            return string.Empty;
        }
    }

    /// <summary>True when the last run is younger than <see cref="RecentWindow"/>.</summary>
    internal static bool IsRecent(DateTime? lastOptimized, DateTime now) =>
        lastOptimized is { } at && now - at < RecentWindow;

    [GeneratedRegex(@"\(([A-Za-z]):\)")]
    private static partial Regex DrivePattern();
}

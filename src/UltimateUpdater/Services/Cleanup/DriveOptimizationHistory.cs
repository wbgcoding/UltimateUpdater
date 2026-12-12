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
/// language of Windows, so the drive is taken from the "(X:)" part only, which every language keeps. Some
/// events name the volume by its label instead ("Windows", no "(C:)"): those count for the drive whose label it
/// is, when that label belongs to one fixed drive only.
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

            return Newest(records, driveLetter, UniqueLabelOf(driveLetter));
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

    /// <summary>Newest time among the records whose text names the drive by its letter; null when none does.</summary>
    internal static DateTime? Newest(IEnumerable<(DateTime Time, string Text)> records, char driveLetter) =>
        Newest(records, driveLetter, volumeLabel: null);

    /// <summary>
    /// Newest time among the records that name the drive by its "(X:)" letter or, when the text carries no letter
    /// at all, by <paramref name="volumeLabel"/> as a whole word. A text with a letter is decided by the letter
    /// alone, so a label never claims an event that names another drive.
    /// </summary>
    internal static DateTime? Newest(IEnumerable<(DateTime Time, string Text)> records, char driveLetter, string? volumeLabel)
    {
        DateTime? best = null;
        foreach (var (time, text) in records)
        {
            var named = DriveOf(text) is { } letter
                ? char.ToUpperInvariant(letter) == char.ToUpperInvariant(driveLetter)
                : NamesLabel(text, volumeLabel);
            if (!named)
                continue;

            if (best is null || time > best)
                best = time;
        }

        return best;
    }

    /// <summary>True when a line of <paramref name="text"/> names the volume by exactly this label (case ignored):
    /// a line that is the label alone (an EventData value holds the volume name), or a line that ends with the label
    /// as a whole word followed only by whitespace or punctuation ("... retrim on Windows."). A longer name that
    /// merely starts with the label ("Windows RE tools"), "Windows7" and "MyWindows" do not match.</summary>
    internal static bool NamesLabel(string text, string? volumeLabel)
    {
        if (string.IsNullOrWhiteSpace(volumeLabel))
            return false;

        var label = volumeLabel.Trim();
        foreach (var line in text.Split('\n'))
        {
            if (string.Equals(line.Trim(), label, StringComparison.OrdinalIgnoreCase))
                return true;

            for (var at = line.IndexOf(label, StringComparison.OrdinalIgnoreCase); at >= 0;
                 at = line.IndexOf(label, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                var before = at == 0 || !char.IsLetterOrDigit(line[at - 1]);
                var end = at + label.Length;
                if (before && line.AsSpan(end).IndexOfAnyExcept(TrailingFiller) < 0)
                    return true;
            }
        }

        return false;
    }

    private static readonly System.Buffers.SearchValues<char> TrailingFiller =
        System.Buffers.SearchValues.Create(" \t\r.,;:!?()[]'\"-");

    /// <summary>The label of the drive when it has one and no other fixed drive carries the same; null otherwise
    /// (an unreadable drive, no label, or a label two drives share cannot tell them apart).</summary>
    private static string? UniqueLabelOf(char driveLetter)
    {
        try
        {
            var fixedDrives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).ToList();
            var drive = fixedDrives.FirstOrDefault(d => char.ToUpperInvariant(d.Name[0]) == char.ToUpperInvariant(driveLetter));
            var label = drive?.VolumeLabel;
            if (string.IsNullOrWhiteSpace(label))
                return null;

            return fixedDrives.Count(d => string.Equals(d.VolumeLabel, label, StringComparison.OrdinalIgnoreCase)) == 1 ? label : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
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

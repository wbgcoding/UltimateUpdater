using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Xml;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Services.Startup;

/// <summary>
/// Reads what Task Manager reads for its "Startup impact" column: the startup measurement files of one account and the
/// last boot duration from the diagnostics log. Both sources need administrator rights (or the service's SYSTEM), and
/// it only reads: nothing is written, no program is started. The folder is the fixed Windows folder from the shell
/// (never an environment variable, never a path from a caller); the account is the one the caller proves with its
/// token, so one account never gets another's files.
/// </summary>
internal static class StartupImpactReader
{
    private const string DiagnosticsLog = "Microsoft-Windows-Diagnostics-Performance/Operational";
    private const long MaxPlausibleBootMs = 24L * 60 * 60 * 1000;

    /// <summary>The fixed folder of the measurement files, or null when the shell cannot name the Windows folder.</summary>
    internal static string? DefaultFolder()
    {
        var windows = KnownFolderPaths.Windows();
        return windows is null ? null : Path.Combine(windows, "System32", "wdi", "LogFiles", "StartupInfo");
    }

    /// <summary>The real read for one account: files of <paramref name="sid"/> plus the last boot time; null when nothing can be read.</summary>
    internal static StartupImpactSnapshot? ReadFor(string sid)
    {
        var folder = DefaultFolder();
        if (folder is null)
            return null;

        var snapshot = ReadFolder(folder, sid);
        snapshot.LastBootMs = LastBootMilliseconds();
        return snapshot;
    }

    /// <summary>
    /// The averaged measurements in <paramref name="folder"/> for <paramref name="sid"/>: the newest five files of that
    /// account, each at most 2 MB, links and other accounts' files left alone. An unreadable folder is an empty result.
    /// </summary>
    internal static StartupImpactSnapshot ReadFolder(string folder, string sid)
    {
        var snapshot = new StartupImpactSnapshot();
        List<FileInfo> candidates;
        try
        {
            var directory = new DirectoryInfo(folder);
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return snapshot;

            candidates = directory.EnumerateFiles("*_StartupInfo*.xml", SearchOption.TopDirectoryOnly)
                .Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint) && f.Length <= StartupInfoParser.MaxFileBytes)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return snapshot;
        }

        var names = StartupInfoParser.NewestFilesOf(candidates.Select(f => (f.Name, f.LastWriteTimeUtc)), sid);
        var parsed = new List<IReadOnlyList<StartupInfoParser.Measured>>();
        foreach (var name in names)
        {
            try
            {
                var bytes = ReadCapped(Path.Combine(folder, name));
                if (bytes is not null && StartupInfoParser.Parse(bytes) is { } file)
                    parsed.Add(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // one unreadable file does not stop the others
            }
        }

        snapshot.Items = StartupInfoParser.Average(parsed);
        return snapshot;
    }

    /// <summary>The file's bytes, or null when it grew past the cap after it was listed; never reads more than the cap plus one byte.</summary>
    private static byte[]? ReadCapped(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buffer = new byte[StartupInfoParser.MaxFileBytes + 1];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0)
                break;

            total += read;
        }

        return total > StartupInfoParser.MaxFileBytes ? null : buffer.AsSpan(0, total).ToArray();
    }

    /// <summary>The newest boot's duration (event 100 of the diagnostics log, <c>BootTime</c>), or null when it cannot be read.</summary>
    internal static long? LastBootMilliseconds()
    {
        try
        {
            var query = new EventLogQuery(DiagnosticsLog, PathType.LogName, "*[System[(EventID=100)]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var record = reader.ReadEvent();
            return record is null ? null : BootTimeOf(record.ToXml());
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException
                                      or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The <c>BootTime</c> data value of an event's XML in milliseconds, or null when absent or implausible.</summary>
    internal static long? BootTimeOf(string eventXml)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1_000_000 };
        try
        {
            using var reader = XmlReader.Create(new StringReader(eventXml), settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Data"
                    && reader.GetAttribute("Name") == "BootTime")
                {
                    return long.TryParse(reader.ReadElementContentAsString().Trim(), System.Globalization.NumberStyles.None,
                        System.Globalization.CultureInfo.InvariantCulture, out var ms) && ms is > 0 and <= MaxPlausibleBootMs
                        ? ms
                        : null;
                }
            }
        }
        catch (XmlException)
        {
            return null;
        }

        return null;
    }
}

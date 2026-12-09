using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using UltimateUpdater.Models;

namespace UltimateUpdater.Services.Startup;

/// <summary>
/// Reads the per-boot startup measurement files Windows keeps in <c>%windir%\System32\wdi\LogFiles\StartupInfo</c>,
/// the files Task Manager's "Startup impact" column is built from. Pure: it gets bytes and file names, never a path
/// from outside, and never throws on hostile input (a file that is too big, has a DTD or is not XML is skipped).
/// <para>
/// Shape this parser expects (an assumption taken from public descriptions of the format; NOT yet checked against a
/// real file on the lab VM, so a different shape reads as "nothing measured" and never as a wrong value): files named
/// <c>&lt;SID&gt;_StartupInfo&lt;N&gt;.xml</c>, one per measured boot, holding <c>Process</c> elements, each with the
/// image path in <c>ImageName</c> (or <c>Image</c> / <c>Path</c>), the CPU time in milliseconds in <c>CpuTime</c> and
/// the disk traffic in bytes in <c>DiskUsage</c>, as attributes or as child elements. Open check on the VM: list the
/// folder as administrator after two reboots and compare the names above.
/// </para>
/// </summary>
internal static partial class StartupInfoParser
{
    internal const int MaxFileBytes = 2 * 1024 * 1024;
    internal const int FilesPerAccount = 5;
    internal const int MaxItems = 2000;
    internal const int MaxProcessesPerFile = 20_000;
    private const int MaxPathLength = 520;

    private static readonly string[] ImageNames = ["ImageName", "Image", "Path"];
    private static readonly string[] CpuNames = ["CpuTime", "Cpu"];
    private static readonly string[] DiskNames = ["DiskUsage", "DiskIo", "Disk"];

    [GeneratedRegex(@"^(S-1-[0-9]+(?:-[0-9]+){1,15})_StartupInfo[0-9]+\.xml\z", RegexOptions.IgnoreCase)]
    private static partial Regex FileNamePattern();

    /// <summary>The account a measurement file belongs to, or null when the name is not of the expected shape.</summary>
    internal static string? SidOfFileName(string fileName)
    {
        var match = FileNamePattern().Match(fileName);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>The names of the newest files of exactly this account (at most <see cref="FilesPerAccount"/>), newest first.</summary>
    internal static IReadOnlyList<string> NewestFilesOf(IEnumerable<(string Name, DateTime WrittenUtc)> files, string sid) =>
        files.Where(f => string.Equals(SidOfFileName(f.Name), sid, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.WrittenUtc)
            .Take(FilesPerAccount)
            .Select(f => f.Name)
            .ToList();

    /// <summary>One process entry of one file: its image path (lower-cased) and its CPU and disk figures.</summary>
    internal readonly record struct Measured(string Path, long CpuMs, long DiskBytes);

    /// <summary>
    /// The process entries of one file's bytes. Null when the content is refused as a whole (over the size cap, a
    /// DTD, not well-formed); an unknown shape is an empty list.
    /// </summary>
    internal static IReadOnlyList<Measured>? Parse(ReadOnlySpan<byte> content)
    {
        if (content.Length is 0 or > MaxFileBytes)
            return null;

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxFileBytes,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
        };

        var found = new List<Measured>();
        try
        {
            using var stream = new MemoryStream(content.ToArray(), writable: false);
            using var reader = XmlReader.Create(stream, settings);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element
                    || !string.Equals(reader.LocalName, "Process", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (found.Count >= MaxProcessesPerFile)
                    break;

                if (ReadProcess(reader) is { } process)
                    found.Add(process);
            }
        }
        catch (XmlException)
        {
            return null;
        }

        return found;
    }

    private static Measured? ReadProcess(XmlReader outer)
    {
        string? image = null, cpu = null, disk = null;
        using (var reader = outer.ReadSubtree())
        {
            reader.Read();
            if (reader.HasAttributes)
            {
                image = Attribute(reader, ImageNames);
                cpu = Attribute(reader, CpuNames);
                disk = Attribute(reader, DiskNames);
            }

            // Child-element form: the direct children of this Process element only.
            var empty = reader.IsEmptyElement;
            if (!empty)
                reader.Read();

            while (!empty && !reader.EOF)
            {
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != 1)
                {
                    reader.Read();
                    continue;
                }

                // Every branch moves the reader on: a field that is already set (an attribute, or an earlier child of
                // the same name) skips the element instead of leaving the reader where it is, which would spin forever.
                var name = reader.LocalName;
                if (image is null && Matches(name, ImageNames))
                    image = reader.ReadElementContentAsString();
                else if (cpu is null && Matches(name, CpuNames))
                    cpu = reader.ReadElementContentAsString();
                else if (disk is null && Matches(name, DiskNames))
                    disk = reader.ReadElementContentAsString();
                else
                    reader.Skip();
            }
        }

        var path = NormalizePath(image);
        return path is null ? null : new Measured(path, Number(cpu), Number(disk));
    }

    private static string? Attribute(XmlReader reader, string[] names)
    {
        foreach (var name in names)
        {
            for (var i = 0; i < reader.AttributeCount; i++)
            {
                reader.MoveToAttribute(i);
                var matches = string.Equals(reader.LocalName, name, StringComparison.OrdinalIgnoreCase);
                var value = matches ? reader.Value : null;
                reader.MoveToElement();
                if (matches)
                    return value;
            }
        }

        return null;
    }

    private static bool Matches(string name, string[] names) =>
        names.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

    private static long Number(string? text) =>
        long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;

    /// <summary>A local drive path (never UNC, never relative), slashes unified, lower-cased: the key the app looks entries up by.</summary>
    private static string? NormalizePath(string? image)
    {
        if (string.IsNullOrWhiteSpace(image))
            return null;

        var path = image.Trim().Trim('"').Replace('/', '\\');
        if (path.Length is < 4 or > MaxPathLength || path.StartsWith(@"\\", StringComparison.Ordinal)
            || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || path.Contains('\0') || path.Contains("\\..\\", StringComparison.Ordinal))
        {
            return null;
        }

        return path.ToLowerInvariant();
    }

    /// <summary>
    /// The average per image over the files it appears in (one file's repeated entries first summed), biggest CPU
    /// first, at most <see cref="MaxItems"/>. A program is averaged only over the boots that measured it, like Task Manager.
    /// </summary>
    internal static List<StartupImpactItem> Average(IEnumerable<IReadOnlyList<Measured>> files)
    {
        var sums = new Dictionary<string, (double Cpu, double Disk, int Files)>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            foreach (var group in file.GroupBy(m => m.Path, StringComparer.Ordinal))
            {
                var cpu = group.Sum(m => (double)m.CpuMs);
                var disk = group.Sum(m => (double)m.DiskBytes);
                sums.TryGetValue(group.Key, out var current);
                sums[group.Key] = (current.Cpu + cpu, current.Disk + disk, current.Files + 1);
            }
        }

        return sums
            .Select(p => new StartupImpactItem
            {
                Path = p.Key,
                CpuMs = (long)Math.Round(p.Value.Cpu / p.Value.Files),
                DiskBytes = (long)Math.Round(p.Value.Disk / p.Value.Files),
            })
            .OrderByDescending(i => i.CpuMs)
            .ThenBy(i => i.Path, StringComparer.Ordinal)
            .Take(MaxItems)
            .ToList();
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The hash list of one driver backup. When the elevated cleanup has exported a package it records the SHA-256 of every
/// <c>.inf</c> and <c>.cat</c> file in the backup folder (<c>hashes.sha256</c>, inside the protected folder). A restore
/// installs only what still matches: the catalog is what pnputil checks the rest of the package against, so a changed
/// or added INF or CAT is refused before any program is run. A backup without a list is not restored.
/// </summary>
internal static class DriverBackupHashes
{
    internal const string ManifestName = "hashes.sha256";

    /// <summary>A list names a few packages; anything larger is not one this code wrote.</summary>
    private const long MaxManifestBytes = 4L * 1024 * 1024;

    private const int MaxFiles = 4000;

    /// <summary>Test seam: opens the protected folder for the (non-administrator) test user around a write into it (the list, or the removal of a failed export's files).</summary>
    internal static Func<string, IDisposable?>? OpenForWriteForTest { get; set; }

    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
        MaxRecursionDepth = 6,
    };

    /// <summary>Every INF and CAT file in the folder (links skipped), at most <see cref="MaxFiles"/> + 1.</summary>
    internal static List<string> PackageFiles(string root) =>
        Directory.EnumerateFiles(root, "*.*", Walk)
            .Where(f => f.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cat", StringComparison.OrdinalIgnoreCase))
            .Take(MaxFiles + 1)
            .ToList();

    /// <summary>
    /// Writes the list for everything the export put into <paramref name="backupRoot"/> so far. True when it was
    /// written (or there was nothing to list); false means the backup cannot be trusted later and the caller must not
    /// remove the package it just exported.
    /// </summary>
    internal static bool Record(string backupRoot, LoggingService logging)
    {
        try
        {
            var files = PackageFiles(backupRoot);
            if (files.Count == 0)
                return true;

            if (files.Count > MaxFiles)
            {
                logging.Warn("Driver cleanup: the backup holds more files than a hash list covers.");
                return false;
            }

            var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupRoot)) + Path.DirectorySeparatorChar;
            var text = new StringBuilder();
            foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var full = Path.GetFullPath(file);
                if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return false;

                text.Append(HashOf(full)).Append("  ").Append(full[prefix.Length..]).Append('\n');
            }

            using var grant = OpenForWriteForTest?.Invoke(backupRoot);
            var target = Path.Combine(backupRoot, ManifestName);
            using var stream = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            stream.Write(new UTF8Encoding(false).GetBytes(text.ToString()));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logging.Warn($"Driver cleanup: could not record the hashes of the backup: {ex.Message}");
            return false;
        }
    }

    internal static string HashOf(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>The list of one backup folder, read for checking files against it.</summary>
    internal sealed class Manifest
    {
        private readonly Dictionary<string, string> _hashes;

        private readonly string _prefix;

        private Manifest(Dictionary<string, string> hashes, string prefix)
        {
            _hashes = hashes;
            _prefix = prefix;
        }

        /// <summary>Null when the folder has no readable list.</summary>
        internal static Manifest? Load(string backupRoot)
        {
            try
            {
                var file = Path.Combine(backupRoot, ManifestName);
                var info = new FileInfo(file);
                if (!info.Exists || info.Length > MaxManifestBytes || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return null;

                var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in File.ReadAllText(file, Encoding.UTF8).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.TrimEnd('\r');
                    if (trimmed.Length < 67 || trimmed[64] != ' ' || trimmed[65] != ' '
                        || !trimmed.AsSpan(0, 64).ToString().All(Uri.IsHexDigit))
                    {
                        return null;
                    }

                    hashes[trimmed[66..]] = trimmed[..64].ToLowerInvariant();
                }

                return new Manifest(hashes, Path.TrimEndingDirectorySeparator(Path.GetFullPath(backupRoot)) + Path.DirectorySeparatorChar);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or DecoderFallbackException)
            {
                return null;
            }
        }

        /// <summary>Null when <paramref name="file"/> is listed and still has its recorded hash, else the reason.</summary>
        internal string? Check(string file)
        {
            var full = Path.GetFullPath(file);
            if (!full.StartsWith(_prefix, StringComparison.OrdinalIgnoreCase))
                return "the file is not inside the backup folder";

            if (!_hashes.TryGetValue(full[_prefix.Length..], out var expected))
                return "the file was not part of the backup when it was made";

            try
            {
                return string.Equals(HashOf(full), expected, StringComparison.Ordinal)
                    ? null
                    : "the file changed since the backup was made";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "the file could not be read";
            }
        }
    }
}

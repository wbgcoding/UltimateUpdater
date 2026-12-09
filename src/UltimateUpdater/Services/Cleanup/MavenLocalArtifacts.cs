using System.IO;
using System.IO.Enumeration;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// Tells the artifacts a build installed into Maven's local repository (<c>mvn install</c>, <c>install:install-file</c>)
/// from the ones Maven downloaded: only the downloaded ones can be fetched again, so only they are cleaned. A version
/// folder counts as installed here when it, or the artifact folder above it, holds <c>maven-metadata-local.xml</c>,
/// when it has no <c>_remote.repositories</c> file, or when that file names no remote repository (or cannot be read).
/// The whole artifact folder of such a version is kept, with the version list files beside it.
/// </summary>
internal static class MavenLocalArtifacts
{
    private const string LocalMetadata = "maven-metadata-local.xml";
    private const string RemoteRecord = "_remote.repositories";

    /// <summary>True when <paramref name="root"/> is the repository folder the catalogue named (same spelling, case aside).</summary>
    internal static bool IsRepository(string root, string repository) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(repository),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>The artifact folders below <paramref name="repository"/> that hold something Maven cannot download again.</summary>
    internal static IReadOnlyList<string> FindKeptFolders(string repository)
    {
        var folders = new Dictionary<string, Facts>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };

            var files = new FileSystemEnumerable<(string Directory, string Name)>(
                repository, static (ref FileSystemEntry entry) => (entry.Directory.ToString(), entry.FileName.ToString()), options)
            {
                ShouldIncludePredicate = static (ref FileSystemEntry entry) => !entry.IsDirectory && IsOfInterest(entry.FileName),
            };

            foreach (var (directory, name) in files)
            {
                folders.TryGetValue(directory, out var facts);
                folders[directory] = name switch
                {
                    LocalMetadata => facts with { LocalMetadata = true },
                    RemoteRecord => facts with { RemoteRecord = true },
                    _ => facts with { Artifact = true },
                };
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A repository that cannot be listed whole cannot be judged: leave all of it alone.
            return [repository];
        }

        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (directory, facts) in folders)
        {
            // A file straight in the repository root is no artifact layout; never keep the whole repository.
            if (!facts.Artifact || !IsStrictlyBelow(directory, repository) || !IsInstalledLocally(directory, facts, folders))
                continue;

            kept.Add(Path.GetDirectoryName(directory) is { Length: > 0 } artifactFolder
                && IsStrictlyBelow(artifactFolder, repository)
                    ? artifactFolder
                    : directory);
        }

        return [.. kept];
    }

    private readonly record struct Facts(bool Artifact, bool LocalMetadata, bool RemoteRecord);

    private static bool IsOfInterest(ReadOnlySpan<char> name) =>
        name.EndsWith(".pom", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
        || name.Equals(LocalMetadata, StringComparison.OrdinalIgnoreCase)
        || name.Equals(RemoteRecord, StringComparison.OrdinalIgnoreCase);

    private static bool IsInstalledLocally(string versionFolder, Facts facts, Dictionary<string, Facts> folders)
    {
        if (facts.LocalMetadata || !facts.RemoteRecord)
            return true;

        if (Path.GetDirectoryName(versionFolder) is { } parent && folders.TryGetValue(parent, out var above) && above.LocalMetadata)
            return true;

        return !NamesARemoteRepository(Path.Combine(versionFolder, RemoteRecord));
    }

    /// <summary>
    /// True when a line of the record (<c>file&gt;repositoryId=</c>) names a repository id: Maven wrote an empty id
    /// for what a build installed. An unreadable record reads as "no remote": the folder is kept.
    /// </summary>
    internal static bool NamesARemoteRepository(string recordFile)
    {
        try
        {
            foreach (var line in File.ReadLines(recordFile))
            {
                if (line.StartsWith('#'))
                    continue;

                var arrow = line.IndexOf('>');
                var equals = line.LastIndexOf('=');
                if (arrow >= 0 && equals > arrow + 1)
                    return true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return false;
    }

    private static bool IsStrictlyBelow(string path, string root) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The on-drive allocation of files that arrive one by one from a recursive walk. A walk visits the files of a
/// folder together, so the folder is listed once through <see cref="AllocatedSizeListing"/> and each file is
/// answered from that listing (a file with a second name counts 0, the rule <see cref="VerifiedDelete"/> frees
/// by); with a <c>linkCheckFloor</c> only a file at or above it is asked, a smaller one counts its plain
/// allocation, for a walk over a big tree where a handle per file is too slow. By default one folder is cached at a time, right for a walk that visits a folder's files together. A
/// depth-first walk interleaves a folder's files with those of its subfolders: it asks for more folders to stay
/// cached (<paramref name="maxCachedFolders"/>, the walk's depth) and says when it is done with one
/// (<see cref="Forget"/>), so a parent is not listed again after every subfolder. A walk that jumps between folders
/// past the cap just lists again, never wrongly. A folder that cannot be listed this way answers with the length
/// the walk itself saw.
/// </summary>
internal sealed class AllocatedSizeLookup(
    Func<string, Action, IEnumerable<ListedEntry>>? listing = null, int maxCachedFolders = 1, long linkCheckFloor = 0)
{
    /// <summary>What one folder's listing held; <paramref name="Complete"/> false when it broke part-way, so a file it lacks may only be unlisted.</summary>
    private sealed record FolderSizes(Dictionary<string, long> Sizes, bool Complete);

    private readonly Func<string, Action, IEnumerable<ListedEntry>> _listing =
        listing ?? ((folder, onError) => AllocatedSizeListing.Entries(folder, onError, linkCheckFloor));
    private readonly Dictionary<string, FolderSizes?> _folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many folders were listed so far (a test reads it).</summary>
    internal int Listings { get; private set; }

    /// <summary>The walk is done with <paramref name="folder"/>: its listing is dropped.</summary>
    internal void Forget(string folder) => _folders.Remove(Path.TrimEndingDirectorySeparator(folder));

    /// <summary>The space <paramref name="file"/> takes up on the drive; <paramref name="walkedLength"/> when the
    /// folder cannot be listed with sizes, or only partly and the file is not among what was listed; 0 for a file a
    /// complete listing no longer holds (it vanished).</summary>
    internal long Allocated(string file, long walkedLength)
    {
        var folder = Path.GetDirectoryName(file);
        if (folder is null)
            return walkedLength;

        if (!_folders.TryGetValue(folder, out var folderSizes))
        {
            var listed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var failed = false;
            Listings++;
            foreach (var entry in _listing(folder, () => failed = true))
                listed[entry.Name] = entry.Allocated;

            folderSizes = failed && listed.Count == 0 ? null : new FolderSizes(listed, !failed);
            if (_folders.Count >= maxCachedFolders)
                _folders.Clear();

            _folders[folder] = folderSizes;
        }

        if (folderSizes is null)
            return walkedLength;

        if (folderSizes.Sizes.TryGetValue(Path.GetFileName(file), out var allocated))
            return allocated;

        return folderSizes.Complete ? 0 : walkedLength;
    }
}

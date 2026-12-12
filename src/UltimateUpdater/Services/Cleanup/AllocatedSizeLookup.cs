using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The on-drive allocation of files that arrive one by one from a recursive walk. A walk visits the files of a
/// folder together, so the folder is listed once through <see cref="AllocatedSizeListing"/> and each file is
/// answered from that listing (a file with a second name counts 0, the rule <see cref="VerifiedDelete"/> frees
/// by). By default one folder is cached at a time, right for a walk that visits a folder's files together. A
/// depth-first walk interleaves a folder's files with those of its subfolders: it asks for more folders to stay
/// cached (<paramref name="maxCachedFolders"/>, the walk's depth) and says when it is done with one
/// (<see cref="Forget"/>), so a parent is not listed again after every subfolder. A walk that jumps between folders
/// past the cap just lists again, never wrongly. A folder that cannot be listed this way answers with the length
/// the walk itself saw.
/// </summary>
internal sealed class AllocatedSizeLookup(Func<string, Action, IEnumerable<ListedEntry>>? listing = null, int maxCachedFolders = 1)
{

    private readonly Func<string, Action, IEnumerable<ListedEntry>> _listing = listing ?? AllocatedSizeListing.Entries;
    private readonly Dictionary<string, Dictionary<string, long>?> _folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many folders were listed so far (a test reads it).</summary>
    internal int Listings { get; private set; }

    /// <summary>The walk is done with <paramref name="folder"/>: its listing is dropped.</summary>
    internal void Forget(string folder) => _folders.Remove(Path.TrimEndingDirectorySeparator(folder));

    /// <summary>The space <paramref name="file"/> takes up on the drive; <paramref name="walkedLength"/> only
    /// when the folder cannot be listed with sizes, 0 for a file the listing no longer holds (it vanished).</summary>
    internal long Allocated(string file, long walkedLength)
    {
        var folder = Path.GetDirectoryName(file);
        if (folder is null)
            return walkedLength;

        if (!_folders.TryGetValue(folder, out var sizes))
        {
            var listed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var failed = false;
            Listings++;
            foreach (var entry in _listing(folder, () => failed = true))
                listed[entry.Name] = entry.Allocated;

            sizes = failed && listed.Count == 0 ? null : listed;
            if (_folders.Count >= maxCachedFolders)
                _folders.Clear();

            _folders[folder] = sizes;
        }

        if (sizes is null)
            return walkedLength;

        return sizes.TryGetValue(Path.GetFileName(file), out var allocated) ? allocated : 0;
    }
}

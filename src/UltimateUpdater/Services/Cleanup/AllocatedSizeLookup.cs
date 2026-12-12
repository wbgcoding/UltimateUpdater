using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The on-drive allocation of files that arrive one by one from a recursive walk. A walk visits the files of a
/// folder together, so the folder is listed once through <see cref="AllocatedSizeListing"/> and each file is
/// answered from that listing (a file with a second name counts 0, the rule <see cref="VerifiedDelete"/> frees
/// by). One folder is cached at a time; a walk that jumps between folders just lists again, never wrongly.
/// A folder that cannot be listed this way answers with the length the walk itself saw.
/// </summary>
internal sealed class AllocatedSizeLookup
{
    private string? directory;
    private Dictionary<string, long>? sizes;

    /// <summary>The space <paramref name="file"/> takes up on the drive; <paramref name="walkedLength"/> only
    /// when the folder cannot be listed with sizes, 0 for a file the listing no longer holds (it vanished).</summary>
    internal long Allocated(string file, long walkedLength)
    {
        var folder = Path.GetDirectoryName(file);
        if (folder is null)
            return walkedLength;

        if (!string.Equals(folder, directory, StringComparison.OrdinalIgnoreCase))
        {
            var listed = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var failed = false;
            foreach (var entry in AllocatedSizeListing.Entries(folder, () => failed = true))
                listed[entry.Name] = entry.Allocated;

            directory = folder;
            sizes = failed && listed.Count == 0 ? null : listed;
        }

        if (sizes is null)
            return walkedLength;

        return sizes.TryGetValue(Path.GetFileName(file), out var allocated) ? allocated : 0;
    }
}

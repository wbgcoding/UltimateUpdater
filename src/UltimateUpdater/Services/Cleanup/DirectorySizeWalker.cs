using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The one bounded way cleanup discovery adds up the size of a folder. Iterative on purpose: a recursive
/// walk over a tree that loops back on itself (a junction cycle of empty folders counts no files, so a
/// file cap alone never stops it) would overflow the stack. A directory that is a reparse point is never
/// entered, so the walk cannot be steered outside the tree it was asked about, and a folder the account
/// cannot read, or one that changes while it is listed, just contributes nothing.
/// </summary>
internal static class DirectorySizeWalker
{
    /// <summary>Hard ceiling for callers that want "deep" without a tighter bound of their own.</summary>
    internal const int DefaultMaxDepth = 32;

    /// <summary>
    /// Sums the space the files below <paramref name="root"/> take up on the drive (allocated size, FILE_STANDARD_INFO.AllocationSize, the unit a
    /// clean reports as freed; a file with a second name counts 0). <paramref name="maxDepth"/> counts sub-folder levels
    /// below the root (0 = the root's own files only); <paramref name="maxFiles"/> ends the walk once that
    /// many files were looked at, so a size shown next to a checkbox stays a hint, not an audited total.
    /// </summary>
    internal static long Measure(
        string root, int maxDepth, int maxFiles, CancellationToken cancellationToken = default) =>
        MeasureWithLimit(root, maxDepth, maxFiles, cancellationToken).Bytes;

    /// <summary>
    /// <see cref="Measure"/> that also says whether a limit ended the walk early (files left unlooked at, or
    /// folders below the depth limit), so the size is then a lower bound and must be shown as one.
    /// </summary>
    internal static (long Bytes, bool IsLowerBound) MeasureWithLimit(
        string root, int maxDepth, int maxFiles, CancellationToken cancellationToken = default)
    {
        var measured = MeasureDetailed(root, maxDepth, maxFiles, cancellationToken);
        return (measured.Allocated, measured.IsLowerBound);
    }

    /// <summary>What a walk found: the space the files take up on the drive (the figure a clean frees, see
    /// <see cref="AllocatedSizeListing"/>), the length of their content beside it, and whether a limit ended
    /// the walk early.</summary>
    internal readonly record struct Measurement(long Allocated, long Logical, bool IsLowerBound);

    /// <summary><see cref="MeasureWithLimit"/> with the content length as well, for a tooltip that explains a
    /// gap between the two.</summary>
    internal static Measurement MeasureDetailed(
        string root, int maxDepth, int maxFiles, CancellationToken cancellationToken = default)
    {
        // The root is never entered when it is itself a link: the sub-folder rule below only covers what is
        // found INSIDE a folder, and a root swapped for a junction would otherwise measure its target.
        try
        {
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
                return new Measurement(0, 0, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Measurement(0, 0, false);
        }

        long total = 0;
        long logical = 0;
        var scanned = 0;
        var limited = false;
        var pending = new Stack<(string Directory, int Depth)>();
        pending.Push((root, 0));

        while (pending.Count > 0 && scanned < maxFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (directory, depth) = pending.Pop();

            // The allocated size comes with the listing: one directory query per folder, not one more call per file.
            // Best-effort measurement; a file that vanished or cannot be read simply contributes nothing.
            foreach (var size in AllocatedSizeListing.Files(directory))
            {
                if (scanned++ >= maxFiles)
                    return new Measurement(total, logical, true);

                total += size.Allocated;
                logical += size.Logical;
            }

            if (depth >= maxDepth)
            {
                limited |= SafeEnumerate.Directories(directory).Any();
                continue;
            }

            foreach (var sub in SafeEnumerate.Directories(directory))
                pending.Push((sub, depth + 1));
        }

        // The file limit reached with folders still waiting means they were never looked at.
        return new Measurement(total, logical, limited || pending.Count > 0);
    }
}

using System.IO;

namespace UltimateUpdater.Services.Cleanup.LargeItems;

/// <summary>How a removal from the "What else is big?" list ended.</summary>
internal enum LargeItemActionResult
{
    /// <summary>The item is gone (moved to the recycle bin or deleted).</summary>
    Done,

    /// <summary>The item was already gone: nothing to do, nothing wrong.</summary>
    Vanished,

    /// <summary>Refused before touching anything: protected, reached through a link, or swapped for a link.</summary>
    Refused,

    /// <summary>Windows needs admin rights for it. The list never elevates.</summary>
    AccessDenied,

    /// <summary>Something kept it: in use, or a link inside the folder that is left alone.</summary>
    Failed,
}

internal readonly record struct LargeItemActionOutcome(LargeItemActionResult Result, long FreedBytes);

/// <summary>
/// Removes one file or folder picked in the "What else is big?" list. The list was built minutes ago, so the
/// path is judged again right before the action: still not protected, not the app's own, not reached through
/// a link, and the leaf itself no link. A permanent delete then goes through handles opened and checked first
/// (<see cref="VerifiedDelete"/> under a locked parent or root), so a folder swapped for a junction in between
/// is refused instead of followed. Links inside a deleted folder are never entered and keep the folder alive.
/// A recycle hands the path to the shell, which cannot take a handle: a pin proves the leaf right before and
/// says afterwards whether that very object reached the bin. Never elevated.
/// </summary>
internal static class LargeItemDeleter
{
    internal static LargeItemActionOutcome Recycle(
        string path, bool isFolder, LoggingService logging, CancellationToken ct = default) =>
        Recycle(path, isFolder, LargeItemProtection.IsProtected, logging, ct);

    internal static LargeItemActionOutcome Delete(string path, bool isFolder, LoggingService logging) =>
        Delete(path, isFolder, LargeItemProtection.IsProtected, logging);

    internal static LargeItemActionOutcome Recycle(
        string path, bool isFolder, Func<string, bool, bool> isProtected, LoggingService logging, CancellationToken ct) =>
        Recycle(path, isFolder, isProtected, logging, ct, RecycleBinDeleter.DeleteToRecycleBin);

    /// <summary>The recycle with the shell call injectable (test seam).</summary>
    internal static LargeItemActionOutcome Recycle(
        string path, bool isFolder, Func<string, bool, bool> isProtected, LoggingService logging, CancellationToken ct,
        Func<string, LoggingService, CancellationToken, bool> recycleByShell)
    {
        if (!TryRecheck(path, isFolder, isProtected, out var full, out var early))
            return early;

        var parent = Path.GetDirectoryName(full)!;
        using var parentLock = LockParent(parent, allowEntriesToBeAdded: true, out var locked);
        if (!locked)
        {
            logging.Warn($"Large items: the folder around '{full}' could not be locked; left alone.");
            return new(LargeItemActionResult.Refused, 0);
        }

        // The shell resolves the path again, so the leaf is proven by a handle right before the call and the same
        // handle says afterwards where that object went (see LargeItemPin).
        using var pin = LargeItemPin.TryOpen(full, isFolder);
        if (pin is null)
        {
            if (!Exists(full, isFolder))
                return new(LargeItemActionResult.Vanished, 0);

            logging.Warn($"Large items: '{full}' is not the plain item that was listed; left alone.");
            return new(LargeItemActionResult.Refused, 0);
        }

        try
        {
            if (!recycleByShell(full, logging, ct))
                return new(Exists(full, isFolder) ? LargeItemActionResult.Failed : LargeItemActionResult.Vanished, 0);

            if (!pin.EndedUpInRecycleBin())
            {
                logging.Warn($"Large items: '{full}' changed while it was recycled; the item that was listed is still there.");
                return new(LargeItemActionResult.Failed, 0);
            }

            return new(LargeItemActionResult.Done, 0);
        }
        catch (UnauthorizedAccessException)
        {
            return new(LargeItemActionResult.AccessDenied, 0);
        }
    }

    internal static LargeItemActionOutcome Delete(
        string path, bool isFolder, Func<string, bool, bool> isProtected, LoggingService logging)
    {
        if (!TryRecheck(path, isFolder, isProtected, out var full, out var early))
            return early;

        try
        {
            return isFolder ? DeleteFolder(full, logging) : DeleteFile(full, logging);
        }
        catch (UnauthorizedAccessException)
        {
            return new(LargeItemActionResult.AccessDenied, 0);
        }
        catch (IOException ex)
        {
            logging.Warn($"Large items: '{full}' could not be deleted: {ex.Message}");
            return new(LargeItemActionResult.Failed, 0);
        }
    }

    /// <summary>The checks that run again immediately before any action. False with the outcome to report.</summary>
    private static bool TryRecheck(
        string path, bool isFolder, Func<string, bool, bool> isProtected,
        out string full, out LargeItemActionOutcome early)
    {
        full = string.Empty;
        early = new(LargeItemActionResult.Refused, 0);

        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                return false;

            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (Path.GetDirectoryName(full) is null)
                return false; // a drive root has no parent and is never a candidate

            if (!Exists(full, isFolder))
            {
                early = new(LargeItemActionResult.Vanished, 0);
                return false;
            }

            if (isProtected(full, isFolder)
                || CleanupSafety.IsOwnPath(full)
                || (isFolder && CleanupSafety.ContainsOwnPath(full))
                || CleanupSafety.AncestryLeadsThroughLink(full)
                || IsReparsePoint(full))
                return false;

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Test seam, invoked with the folder right after its files went and before its subfolders are removed.</summary>
    internal static readonly AsyncLocal<Action<string>?> BeforeEmptyFoldersForTest = new();

    private static bool Exists(string full, bool isFolder) => isFolder ? Directory.Exists(full) : File.Exists(full);

    private static bool IsReparsePoint(string full) =>
        (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0;

    /// <summary>Locks the folder that holds the item. A drive root cannot be a link and is not locked; any other
    /// parent that cannot be locked (it leads through a link, or is not a plain directory) stops the action.</summary>
    private static Microsoft.Win32.SafeHandles.SafeFileHandle? LockParent(
        string parent, bool allowEntriesToBeAdded, out bool locked)
    {
        if (string.Equals(Path.GetPathRoot(parent), parent, StringComparison.OrdinalIgnoreCase))
        {
            locked = true;
            return null;
        }

        var handle = CleanupSafety.TryLockForUse(parent, allowEntriesToBeAdded);
        locked = handle is not null;
        return handle;
    }

    private static LargeItemActionOutcome DeleteFile(string full, LoggingService logging)
    {
        var parent = Path.GetDirectoryName(full)!;
        using var parentLock = LockParent(parent, allowEntriesToBeAdded: false, out var locked);
        if (!locked)
        {
            logging.Warn($"Large items: the folder around '{full}' could not be locked; left alone.");
            return new(LargeItemActionResult.Refused, 0);
        }

        var root = parentLock is null ? Path.GetPathRoot(parent)! : VerifiedDelete.FinalPathOf(parentLock);
        if (root is null)
            return new(LargeItemActionResult.Refused, 0);

        // A drive root's own final path ends in a separator and the file is inside it; the long-path prefix
        // a handle reports is added so the comparison is between like forms.
        if (parentLock is null)
            root = VerifiedDelete.ToExtendedPath(root);

        var outcome = VerifiedDelete.TryDeleteFile(root, full, out var size);
        return outcome switch
        {
            VerifiedDelete.Outcome.Deleted => new(LargeItemActionResult.Done, size),
            VerifiedDelete.Outcome.Vanished => new(LargeItemActionResult.Vanished, 0),
            _ => new(LargeItemActionResult.Refused, 0),
        };
    }

    private static LargeItemActionOutcome DeleteFolder(string full, LoggingService logging)
    {
        long freed = 0;
        var kept = false;
        using (var rootLock = CleanupSafety.TryLockForUse(full))
        {
            if (rootLock is null || VerifiedDelete.FinalPathOf(rootLock) is not { } rootFinal)
            {
                logging.Warn($"Large items: '{full}' could not be locked for use; left alone.");
                return new(LargeItemActionResult.Refused, 0);
            }

            var directories = new List<string> { full };
            for (var i = 0; i < directories.Count; i++)
                directories.AddRange(SafeEnumerate.Directories(directories[i], () => kept = true));

            foreach (var directory in directories)
                foreach (var file in EnumerateFiles(directory, () => kept = true))
                {
                    try
                    {
                        var outcome = VerifiedDelete.TryDeleteFile(rootFinal, file, out var size);
                        if (outcome == VerifiedDelete.Outcome.Deleted)
                            freed += size;
                        else if (outcome == VerifiedDelete.Outcome.Refused)
                        {
                            kept = true;
                            logging.Warn($"Large items: '{file}' is not inside '{full}' any more; left alone.");
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        kept = true; // in use or not ours: it stays, and so does the folder around it
                    }
                }

            BeforeEmptyFoldersForTest.Value?.Invoke(full);

            foreach (var directory in directories.Skip(1).OrderByDescending(d => d.Count(c => c == Path.DirectorySeparatorChar)))
            {
                try
                {
                    // A subfolder that was swapped for a link or resolves outside the root is refused: it stays.
                    if (VerifiedDelete.TryDeleteEmptyDirectory(rootFinal, directory)
                        is not (VerifiedDelete.Outcome.Deleted or VerifiedDelete.Outcome.Vanished))
                    {
                        kept = true;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    kept = true;
                }
            }
        }

        if (kept)
        {
            // Something stayed (a link, a file in use, a folder that could not be read): the folder stays too.
            return new(LargeItemActionResult.Failed, freed);
        }

        // The folder cannot go while its own lock is open. It is empty now: removed through the locked parent.
        var parent = Path.GetDirectoryName(full)!;
        using var parentLock = LockParent(parent, allowEntriesToBeAdded: false, out var locked);
        if (!locked)
            return new(LargeItemActionResult.Failed, freed);

        try
        {
            var parentFinal = parentLock is null ? null : VerifiedDelete.FinalPathOf(parentLock);
            if (parentLock is null)
                parentFinal = VerifiedDelete.ToExtendedPath(Path.GetPathRoot(parent)!);

            if (parentFinal is null)
                return new(LargeItemActionResult.Failed, freed);

            var outcome = VerifiedDelete.TryDeleteEmptyDirectory(parentFinal, full);
            return outcome is VerifiedDelete.Outcome.Deleted or VerifiedDelete.Outcome.Vanished
                ? new(LargeItemActionResult.Done, freed)
                : new(LargeItemActionResult.Failed, freed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(LargeItemActionResult.Failed, freed);
        }
    }

    /// <summary>Every file entry of one folder, links included (a file link is then refused by the verified delete
    /// and keeps the folder).</summary>
    private static IEnumerable<string> EnumerateFiles(string directory, Action onError)
    {
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(directory).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            onError();
            return [];
        }

        return files;
    }
}

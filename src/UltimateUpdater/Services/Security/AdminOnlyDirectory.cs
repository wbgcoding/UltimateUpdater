using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Services.Security;

/// <summary>
/// Folders under <c>%ProgramData%</c> that only administrators may change. ProgramData lets any user create
/// subfolders and hands them CREATOR OWNER rights, so a user can pre-create a level or swap it for a junction;
/// whatever runs as SYSTEM or elevated must therefore make every level itself, born protected, and refuse one that
/// already exists unless it is a real directory owned by an administrator.
/// </summary>
internal static class AdminOnlyDirectory
{
    /// <summary>Creates the directory with the admin-only protected ACL when it is missing, then demands that
    /// what is there is a real directory (no reparse point) with a trusted owner.</summary>
    internal static bool Ensure(string path, bool usersCanRead)
    {
        if (!DriverBackupStaging.PathExists(path))
            DriverBackupStaging.ParentSecurity(usersCanRead).CreateDirectory(path);

        return IsTrustedExisting(path);
    }

    /// <summary>Checks without creating anything: the path is a real directory (no reparse point) owned by
    /// Administrators or SYSTEM. For readers that must never make a folder.</summary>
    internal static bool IsTrustedExisting(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null)
                return false;

            var security = info.GetAccessControl(AccessControlSections.Owner);
            return security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
                && DriverBackupStaging.IsTrustedFolderOwner(owner, DriverBackupStaging.ExtraTrustedOwner());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary><see cref="IsTrustedExisting"/> on every level in order; the first refused level stops it.</summary>
    internal static bool VerifyAll(IEnumerable<string> levels) => levels.All(IsTrustedExisting);

    /// <summary>
    /// <see cref="Ensure"/> on every level in order (parent first). The first refused level stops it: nothing
    /// below it is created or written. Any failure to create a level counts as refused.
    /// </summary>
    internal static bool EnsureAll(IEnumerable<string> levels, bool usersCanRead)
    {
        try
        {
            foreach (var level in levels)
            {
                if (!Ensure(level, usersCanRead))
                    return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or InvalidOperationException)
        {
            return false;
        }
    }
}

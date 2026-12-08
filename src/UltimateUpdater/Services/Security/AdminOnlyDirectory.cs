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
    /// Administrators or SYSTEM, and no other account may write, append, delete in it or change its permissions or
    /// owner. For readers that must never make a folder.</summary>
    internal static bool IsTrustedExisting(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null)
                return false;

            var security = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            var extra = DriverBackupStaging.ExtraTrustedOwner();
            return security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
                && DriverBackupStaging.IsTrustedFolderOwner(owner, extra)
                && OnlyTrustedCanChange(security, extra);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            return false;
        }
    }

    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier TrustedInstaller =
        new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    private static readonly SecurityIdentifier CreatorOwner = new(WellKnownSidType.CreatorOwnerSid, null);

    /// <summary>Everything that lets an account change what a folder holds or who may: adding files or
    /// subfolders, deleting, rewriting the permissions or the owner. The raw generic bits sit in a stored entry
    /// unexpanded and stand for all of it.</summary>
    private const FileSystemRights Changing =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
        | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership
        | (FileSystemRights)0x10000000 | (FileSystemRights)0x40000000;

    /// <summary>
    /// False when an allow entry gives one of the <see cref="Changing"/> rights to any account other than
    /// Administrators, SYSTEM, TrustedInstaller or <paramref name="extraTrusted"/> (a test process' own account
    /// under a redirected root, never on a real machine). Inherit-only entries count too: they are the rights of
    /// every child made later. Deny entries are not subtracted, so a mixed list errs towards refusing. Without
    /// this an owner check alone passes a folder an administrator once opened to Users, and the service would
    /// then trust (or write) a file that user could replace.
    /// </summary>
    internal static bool OnlyTrustedCanChange(FileSystemSecurity security, SecurityIdentifier? extraTrusted)
    {
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || (rule.FileSystemRights & Changing) == 0)
                continue;

            if (rule.IdentityReference is not SecurityIdentifier sid)
                return false;

            if (sid.Equals(Administrators) || sid.Equals(LocalSystem) || sid.Equals(TrustedInstaller) || sid.Equals(CreatorOwner)
                || (extraTrusted is not null && sid.Equals(extraTrusted)))
            {
                continue;
            }

            return false;
        }

        return true;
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

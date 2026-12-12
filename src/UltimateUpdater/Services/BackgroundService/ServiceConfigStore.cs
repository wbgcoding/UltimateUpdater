using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Security;

namespace UltimateUpdater.Services.BackgroundService;

/// <summary>
/// <c>%ProgramData%\UltimateUpdater\service\users\&lt;SID&gt;.json</c>, one file per account. Writing happens only in the
/// elevated worker; the service and the <c>--via-service</c> worker only read. A file counts only when its name is a
/// valid SID, it is a real file (no link) owned by Administrators or SYSTEM, it is at most
/// <see cref="ServiceConfig.MaxBytes"/> and it passes <see cref="ServiceConfigValidator"/>; anything else is skipped
/// with a log line and never acted on.
/// </summary>
internal sealed class ServiceConfigStore(
    ServiceFolders folders, ServiceLog log, Func<IReadOnlySet<string>>? adminRowIds = null) : IServiceConfigSource
{
    private const string Extension = ".json";
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdministratorsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier UsersSid = new(WellKnownSidType.BuiltinUsersSid, null);

    private Func<IReadOnlySet<string>> AdminRows => adminRowIds ?? DefaultAdminRows;

    /// <summary>
    /// The cleanup rows that need administrator rights and may run unattended (<see cref="CleanupHeadlessRules"/>), as the
    /// catalogue lists them on this machine. The service is SYSTEM
    /// and no worker, so the own-data rows are left out (none needs admin): resolving them would run the app data
    /// folder initializer, which creates and migrates folders, as SYSTEM.
    /// </summary>
    internal static IReadOnlySet<string> DefaultAdminRows() =>
        CleanupHeadlessRules.UnattendedAdminRowIds(CleanupCatalog.BuildFor(null, null, ownData: false));

    /// <summary>The service's read: makes the folders when they are missing (the service is SYSTEM) and refuses an untrusted level.</summary>
    public IReadOnlyList<ServiceUserConfig> LoadAll()
    {
        if (!folders.EnsureUsers())
        {
            log.Warn("The folder of the account configs is a link or not owned by an administrator; no config was read.");
            return [];
        }

        return ReadAll();
    }

    /// <summary>The same read without ever creating a folder, for the <c>--via-service</c> worker.</summary>
    internal IReadOnlyList<ServiceUserConfig> LoadAllReadOnly()
    {
        if (!AdminOnlyDirectory.VerifyAll(folders.UserLevels))
        {
            log.Warn("The folder of the account configs is missing, a link or not owned by an administrator; no config was read.");
            return [];
        }

        return ReadAll();
    }

    /// <summary>One account's config, read only; null when there is none or it is not trusted.</summary>
    internal ServiceConfig? LoadOneReadOnly(string sid) =>
        AdminOnlyDirectory.VerifyAll(folders.UserLevels) && IsSid(sid) ? ReadOne(PathFor(sid), sid) : null;

    private List<ServiceUserConfig> ReadAll()
    {
        var result = new List<ServiceUserConfig>();
        string[] files;
        try
        {
            files = Directory.GetFiles(folders.Users);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warn("The folder of the account configs could not be listed.");
            return result;
        }

        foreach (var file in files)
        {
            var sid = Path.GetFileNameWithoutExtension(file);
            if (!string.Equals(Path.GetExtension(file), Extension, StringComparison.OrdinalIgnoreCase) || !IsSid(sid))
            {
                log.Warn($"Skipped '{Path.GetFileName(file)}' in the account configs: the name is not an account id.");
                continue;
            }

            if (ReadOne(file, sid) is { } config)
                result.Add(new ServiceUserConfig(sid, config));
        }

        return result;
    }

    private ServiceConfig? ReadOne(string file, string sid)
    {
        try
        {
            var info = new FileInfo(file);

            // No file is no config, not a link: the attributes of a missing file read as -1, every flag set.
            if (!info.Exists && info.LinkTarget is null)
                return null;

            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null)
            {
                log.Warn($"Skipped the config of {sid}: it is a link.");
                return null;
            }

            // One handle for size, owner and content: the file cannot be swapped between the checks and the read.
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);

            if (stream.Length > ServiceConfig.MaxBytes)
            {
                log.Warn($"Skipped the config of {sid}: it is larger than allowed.");
                return null;
            }

            var owner = stream.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner is null || !DriverBackupStaging.IsTrustedFolderOwner(owner, DriverBackupStaging.ExtraTrustedOwner()))
            {
                log.Warn($"Skipped the config of {sid}: it is not owned by an administrator.");
                return null;
            }

            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            var config = ServiceConfigValidator.Parse(bytes);
            string? error = null;
            if (config is null || !ServiceConfigValidator.TryValidate(config, AdminRows, out error))
            {
                log.Warn($"Skipped the config of {sid}: {error ?? "it is not valid JSON of the expected shape"}.");
                return null;
            }

            return config;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or InvalidOperationException)
        {
            log.Warn($"The config of {sid} could not be read.");
            return null;
        }
    }

    /// <summary>
    /// The elevated worker's write: every level is made protected first (a refused level fails and writes nothing),
    /// the content goes to a temp file in the same folder with a born-protected ACL, then replaces the old file in one move.
    /// </summary>
    internal bool Write(string sid, ServiceConfig config, out string? error)
    {
        error = null;
        if (!IsSid(sid))
        {
            error = "not an account id";
            return false;
        }

        var bytes = ServiceConfigValidator.Serialize(config);
        if (bytes.Length > ServiceConfig.MaxBytes)
        {
            error = "the config is larger than allowed";
            return false;
        }

        if (!folders.EnsureUsers())
        {
            error = "a folder of the service is a link or not owned by an administrator";
            return false;
        }

        var target = PathFor(sid);
        var temp = Path.Combine(folders.Users, $"{sid}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = CreateProtectedFile(temp))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, target, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            error = "the config file could not be written";
            log.Warn($"The config of {sid} could not be written: {ex.Message}");
            TryDelete(temp);
            return false;
        }
    }

    /// <summary>Removes only this account's file; false when a level is untrusted or the file could not be removed.</summary>
    internal bool Delete(string sid, out string? error)
    {
        error = null;
        if (!IsSid(sid))
        {
            error = "not an account id";
            return false;
        }

        if (!folders.EnsureUsers())
        {
            error = "a folder of the service is a link or not owned by an administrator";
            return false;
        }

        try
        {
            File.Delete(PathFor(sid));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "the config file could not be removed";
            return false;
        }
    }

    internal static bool IsSid(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 184 || !text.StartsWith("S-1-", StringComparison.Ordinal))
            return false;

        try
        {
            return new SecurityIdentifier(text).Value.Equals(text, StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private string PathFor(string sid) => Path.Combine(folders.Users, sid + Extension);

    /// <summary>Born with its own ACL (inheritance off): Administrators and SYSTEM full control, users read only, owner Administrators.</summary>
    private static FileStream CreateProtectedFile(string path)
    {
        var security = new FileSecurity();
        if (DriverBackupStaging.ExpectedOwner() is { } owner)
            security.SetOwner(owner);

        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(AdministratorsSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(UsersSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));

        // Under a redirected test root the creating (non-admin) account keeps its own control so it can move the file on.
        if (DriverBackupStaging.ExtraTrustedOwner() is { } extra)
            security.AddAccessRule(new FileSystemAccessRule(extra, FileSystemRights.FullControl, AccessControlType.Allow));

        return new FileInfo(path).Create(
            FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.ReadData, FileShare.None, 4096, FileOptions.WriteThrough, security);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a stray temp file is harmless: its name is not an account id, so no reader takes it
        }
    }
}

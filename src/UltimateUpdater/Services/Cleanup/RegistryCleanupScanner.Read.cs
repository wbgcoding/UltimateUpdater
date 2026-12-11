using System.IO;
using Microsoft.Win32;

namespace UltimateUpdater.Services.Cleanup;

public static partial class RegistryCleanupScanner
{
    private static IReadOnlyList<string> SubKeyNames(string keyPath)
    {
        try
        {
            using var key = OpenReadable(keyPath);
            return key?.GetSubKeyNames() ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return [];
        }
    }

    private static string? ReadValue(string keyPath, string valueName)
    {
        try
        {
            using var key = OpenReadable(keyPath);
            return key?.GetValue(valueName) as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static int? ReadDwordValue(string keyPath, string valueName)
    {
        try
        {
            using var key = OpenReadable(keyPath);
            return key?.GetValue(valueName) is int value ? value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a root key exists at all, independent of what <c>reg.exe export</c> says about it; used by
    /// <see cref="RegistryBackupService"/> to tell "nothing to back up here" apart from "the export
    /// actually failed" without trusting reg.exe's own exit code for that distinction.
    /// </summary>
    public static bool KeyExists(string keyPath)
    {
        using var key = OpenReadable(keyPath);
        return key is not null;
    }

    private static RegistryKey? OpenReadable(string keyPath) => Open(keyPath, writable: false);

    private static RegistryKey? OpenWritable(string keyPath, LoggingService logging) => Open(keyPath, writable: true, logging);

    internal static RegistryKey? Open(string keyPath, bool writable, LoggingService? logging = null)
    {
        var separator = keyPath.IndexOf('\\');
        if (separator <= 0)
            return null;

        // A user-writable HKCU key can be turned into a link to HKLM, which plain OpenSubKey follows at
        // every component; the elevated delete would then act on the target.
        if (keyPath.AsSpan(0, separator).SequenceEqual("HKCU") && separator + 1 < keyPath.Length)
        {
            try
            {
                return RegistryBackupService.OpenHkcuLinkSafe(keyPath[(separator + 1)..], writable, logging);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // A key that vanished mid-walk (ERROR_KEY_DELETED while its link marker was read) is just
                // not there, same as in the branch below.
                return null;
            }
        }

        // Opened for writing, the parent of a finding is the one place a link planted below a root could
        // redirect an elevated delete. The root itself is admin-only ancestry and may be a real link (the
        // WOW6432Node roots are), so it is resolved the plain way; only what lies below it is walked link by link.
        if (writable && keyPath.AsSpan(0, separator).SequenceEqual("HKLM") && separator + 1 < keyPath.Length)
        {
            try
            {
                return OpenHklmForWrite(keyPath, logging);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return null;
            }
        }

        var root = keyPath[..separator] switch
        {
            "HKLM" => Registry.LocalMachine,
            "HKCU" => Registry.CurrentUser,
            _ => null,
        };

        try
        {
            return root?.OpenSubKey(keyPath[(separator + 1)..], writable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    private static RegistryKey? OpenHklmForWrite(string keyPath, LoggingService? logging)
    {
        if (SplitAtHklmRoot(keyPath) is not var (root, remainder))
            return null;

        var rootSubKey = root[(root.IndexOf('\\') + 1)..];
        if (remainder.Length == 0)
            return Registry.LocalMachine.OpenSubKey(rootSubKey, writable: true);

        using var rootKey = Registry.LocalMachine.OpenSubKey(rootSubKey, writable: false);
        if (rootKey is null)
            return null;

        return RegistryBackupService.OpenBelowLinkSafe(rootKey.Handle, remainder, writable: true, logging: logging, displayRoot: "HKLM");
    }
}

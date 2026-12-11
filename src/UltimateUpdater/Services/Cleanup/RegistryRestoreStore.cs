using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace UltimateUpdater.Services.Cleanup;

internal enum RestoreCreateKind
{
    Created,
    AlreadyPresent,
    ParentMissing,
    Failed,
}

internal readonly record struct RestoreCreateResult(RestoreCreateKind Kind, string? Reason = null);

/// <summary>The write side of a registry restore; the validation in front of it is not part of it, so a test can
/// swap this one and still exercise every refusal.</summary>
internal interface IRestoreRegistryStore
{
    /// <summary>Creates <paramref name="key"/> with its values when it does not exist; never changes an existing key.</summary>
    RestoreCreateResult Create(RestoreKeyDto key, LoggingService logging);
}

/// <summary>
/// The real store. The parent is opened through the same link-safe helpers the registry cleanup deletes with
/// (<see cref="RegistryCleanupScanner.Open"/>), the key is created with <c>REG_OPTION_OPEN_LINK</c> so a link that
/// sits at its name is never followed, and values are written only when the call itself reported that it CREATED
/// the key (<c>REG_CREATED_NEW_KEY</c>): a key that was there is left exactly as it is. A failed value write removes
/// the key made a moment ago through its own handle (opened with DELETE access, <c>NtDeleteKey</c>), never by its
/// name, so a link put at that name in the meantime is never followed; a half restored entry never stays.
/// </summary>
internal sealed class RegistryRestoreStore : IRestoreRegistryStore
{
    private const int KeyReadWrite = 0x2001F;
    private const int DeleteAccess = 0x10000;
    private const int RegOptionOpenLink = 0x8;
    private const int RegCreatedNewKey = 1;

    public RestoreCreateResult Create(RestoreKeyDto key, LoggingService logging)
    {
        var separator = key.KeyPath.LastIndexOf('\\');
        var name = key.KeyPath[(separator + 1)..];

        try
        {
            using var parent = RegistryCleanupScanner.Open(key.KeyPath[..separator], writable: true, logging);
            if (parent is null)
                return new RestoreCreateResult(RestoreCreateKind.ParentMissing, "the parent key does not exist");

            var error = RegCreateKeyExW(
                parent.Handle, name, 0, null, RegOptionOpenLink, KeyReadWrite | DeleteAccess, IntPtr.Zero,
                out var handle, out var disposition);
            if (error != 0)
                return new RestoreCreateResult(RestoreCreateKind.Failed, $"the key could not be created (error {error})");

            using (handle)
            {
                if (disposition != RegCreatedNewKey)
                    return new RestoreCreateResult(RestoreCreateKind.AlreadyPresent);

                foreach (var value in key.Values)
                {
                    var set = RegSetValueExW(handle, value.Name, 0, value.Type, value.Data, value.Data.Length);
                    if (set != 0)
                    {
                        if (NtDeleteKey(handle.DangerousGetHandle()) < 0)
                            logging.Warn($"Registry restore: the half-made key '{key.KeyPath}' could not be removed again.");

                        return new RestoreCreateResult(RestoreCreateKind.Failed, $"a value could not be written (error {set})");
                    }
                }
            }

            return new RestoreCreateResult(RestoreCreateKind.Created);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                       or ArgumentException)
        {
            return new RestoreCreateResult(RestoreCreateKind.Failed, ex.Message);
        }
    }

    /// <summary>Marks the key behind an open handle (opened with DELETE access) for deletion; it goes when the last
    /// handle closes. A negative NTSTATUS means it failed.</summary>
    [DllImport("ntdll.dll")]
    private static extern int NtDeleteKey(IntPtr keyHandle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegCreateKeyExW(
        SafeRegistryHandle hKey, string lpSubKey, int reserved, string? lpClass, int dwOptions, int samDesired,
        IntPtr lpSecurityAttributes, out SafeRegistryHandle phkResult, out int lpdwDisposition);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int RegSetValueExW(
        SafeRegistryHandle hKey, string lpValueName, int reserved, uint dwType, byte[] lpData, int cbData);
}

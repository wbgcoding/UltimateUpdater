using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>Builds registry export text and the protected machine copy for the restore tests.</summary>
internal static class RestoreTestData
{
    internal const string BackupName = "ultimate updater registry backup 01.02.2026.reg";

    /// <summary>A registry export holding the records, every value in the generic <c>hex(type)</c> form.</summary>
    internal static string RegText(params RestoreKeyDto[] keys)
    {
        var sb = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
        foreach (var key in keys)
        {
            var path = key.KeyPath
                .Replace(@"HKLM\", @"HKEY_LOCAL_MACHINE\", StringComparison.Ordinal)
                .Replace(@"HKCU\", @"HKEY_CURRENT_USER\", StringComparison.Ordinal);
            sb.Append('[').Append(path).Append("]\r\n");
            foreach (var value in key.Values)
            {
                var name = value.Name.Length == 0
                    ? "@"
                    : "\"" + value.Name.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
                var hex = string.Join(',', value.Data.Select(b => b.ToString("x2")));
                sb.Append(name).Append('=').Append(value.Type == 3 ? "hex:" : $"hex({value.Type:x}):").Append(hex).Append("\r\n");
            }

            sb.Append("\r\n");
        }

        return sb.ToString();
    }

    /// <summary>The protected machine copy for <paramref name="backupName"/>, written the way the elevated cleanup does
    /// (needs <see cref="DriverBackupStaging.ProgramDataRootOverride"/>).</summary>
    internal static bool KeepCopy(string backupName, LoggingService logging, params RestoreKeyDto[] keys) =>
        RegistryMachineBackup.Keep(backupName, RegText(keys), retention: 5, logging);

    internal static RestoreKeyDto Key(string path, params RestoreValueDto[] values) =>
        new() { KeyPath = path, Values = [.. values] };

    internal static RestoreValueDto Text(string name, string value) =>
        new() { Name = name, Type = 1, Data = Encoding.Unicode.GetBytes(value + "\0") };

    /// <summary>
    /// Opens one protected folder for the test user (a test process is no administrator) and closes it again when the
    /// handle is disposed, so the exact ACL the code checks is back afterwards. Plug into
    /// <see cref="RegistryMachineBackup.OpenForWriteForTest"/>.
    /// </summary>
    internal static IDisposable? GrantWrite(string folder)
    {
        var me = WindowsIdentity.GetCurrent().User!;
        var rule = new FileSystemAccessRule(
            me, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow);
        var info = new DirectoryInfo(folder);
        var security = info.GetAccessControl();
        security.AddAccessRule(rule);
        info.SetAccessControl(security);
        return new Undo(() =>
        {
            try
            {
                var again = new DirectoryInfo(folder);
                if (!again.Exists)
                    return;

                var current = again.GetAccessControl();
                current.RemoveAccessRule(rule);
                again.SetAccessControl(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        });
    }

    private sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}

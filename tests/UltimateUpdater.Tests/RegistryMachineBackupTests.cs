using System.IO;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.Tests;

/// <summary>What the backup hands the elevated cleanup to keep as its protected machine copy.</summary>
[Trait("Layer", "Integration")]
public sealed class RegistryMachineBackupTests : IDisposable
{
    private readonly string _folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "wu-machinecopy-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", true)]
    [InlineData(@"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", true)]
    [InlineData(@"hklm\software\microsoft\windows\currentversion\uninstall", false)]
    [InlineData(@"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", false)]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false)]
    public void Only_a_machine_uninstall_root_goes_into_the_protected_copy(string root, bool expected) =>
        Assert.Equal(expected, RegistryBackupService.IsMachineUninstallRoot(root));

    [Fact]
    public async Task The_machine_text_is_only_produced_when_asked_for_and_holds_no_user_hive()
    {
        var roots = new[] { WindowsRegistryRoots.Uninstall[0], WindowsRegistryRoots.Uninstall[2] };

        var without = await RegistryBackupService.BackupRootsBeforeWriteAsync(
            roots, _folder, 5, new LoggingService(), CancellationToken.None);
        var with = await RegistryBackupService.BackupRootsBeforeWriteAsync(
            roots, _folder, 5, new LoggingService(), CancellationToken.None, keepMachineUninstallText: true);

        Assert.NotNull(without);
        Assert.Null(without.MachineUninstallText);
        Assert.NotNull(with);
        Assert.False(string.IsNullOrEmpty(with.MachineUninstallText));
        Assert.Contains("HKEY_LOCAL_MACHINE", with.MachineUninstallText);
        Assert.DoesNotContain("HKEY_CURRENT_USER", with.MachineUninstallText);
    }
}

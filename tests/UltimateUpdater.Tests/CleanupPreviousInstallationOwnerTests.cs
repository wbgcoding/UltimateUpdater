using System.Security.Principal;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A standard user can create <c>Windows.old</c> or <c>$Windows.~BT</c> in the system drive root. Such a
/// folder is neither measured nor handed to the elevated cleanmgr run; only an installer account's own folder is.</summary>
[Trait("Layer", "Integration")]
public class CleanupPreviousInstallationOwnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wu-prev-owner-" + Guid.NewGuid());
    private readonly LoggingService _logging = new();

    private string Folder(string name, int size)
    {
        var folder = Path.Combine(_root, name);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "a.bin"), new byte[size]);
        return folder;
    }

    private static CleanupTarget Row() => new(
        "windows-old", "x", "y", CleanupKind.DiskCleanup, DefaultEnabled: false,
        RiskLevel: CleanupRiskLevel.Risky, ConsequenceKey: "x", NeedsElevation: true)
    {
        DiskCleanupHandlers = [CleanupTarget.PreviousInstallationsHandler],
    };

    [Fact]
    public void Only_a_folder_an_installer_account_owns_is_measured()
    {
        var system = Folder("Windows.old", 1000);
        var planted = Folder("$Windows.~BT", 500);
        var service = new CleanupService(_logging)
        {
            WindowsOldFolders = () => [system, planted],
            PreviousInstallationOwner = path => path == planted ? FakeSystemDrive.PlainUser : FakeSystemDrive.InstallerOwner,
        };

        var entries = service.MeasureWindowsOld(CancellationToken.None);

        Assert.Equal(system, Assert.Single(entries).Path);
    }

    [Fact]
    public async Task The_previous_installations_run_is_refused_while_one_folder_has_another_owner()
    {
        var system = Folder("Windows.old", 1000);
        var planted = Folder("$Windows.~WS", 500);
        var marker = Path.Combine(_root, "cleanmgr-ran.txt");
        var script = Path.Combine(_root, "cleanmgr.cmd");
        File.WriteAllText(script, $"@echo off\r\necho ran > \"{marker}\"\r\n");
        var written = new List<int>();

        var outcome = await new CleanupService(_logging)
        {
            CleanmgrExecutable = script,
            SagesetProfileWriterFor = (number, _) => { written.Add(number); return true; },
            WindowsOldFolders = () => [system, planted],
            PreviousInstallationOwner = path => path == planted ? FakeSystemDrive.PlainUser : FakeSystemDrive.InstallerOwner,
        }.CleanAsync(Row(), null, CancellationToken.None);

        Assert.True(outcome.Failed);
        Assert.Empty(written);
        Assert.False(File.Exists(marker), "cleanmgr must not start");
        Assert.True(File.Exists(Path.Combine(planted, "a.bin")));
    }

    [Fact]
    public async Task The_previous_installations_run_starts_when_every_folder_is_owned_by_the_system()
    {
        var system = Folder("Windows.old", 1000);
        var marker = Path.Combine(_root, "cleanmgr-ran.txt");
        var script = Path.Combine(_root, "cleanmgr.cmd");
        File.WriteAllText(script, $"@echo off\r\necho ran > \"{marker}\"\r\n");

        var outcome = await new CleanupService(_logging)
        {
            CleanmgrExecutable = script,
            SagesetProfileWriterFor = (_, _) => true,
            WindowsOldFolders = () => [system],
            PreviousInstallationOwner = _ => FakeSystemDrive.InstallerOwner,
        }.CleanAsync(Row(), null, CancellationToken.None);

        Assert.False(outcome.Failed);
        Assert.True(File.Exists(marker));
    }

    [Fact]
    public void A_folder_the_current_user_created_is_not_measured_by_its_real_owner()
    {
        var self = WindowsIdentity.GetCurrent().Owner;
        if (self is null || CleanupSafety.IsInstallerOwner(self))
            return; // an elevated run owns what it creates as an administrator; nothing to prove here

        var folder = Folder("Windows.old", 1000);
        var service = new CleanupService(_logging) { WindowsOldFolders = () => [folder] };

        Assert.Empty(service.MeasureWindowsOld(CancellationToken.None));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}

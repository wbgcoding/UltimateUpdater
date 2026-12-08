using System.Security.Principal;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A fake system drive root in the temp folder, so the driver installer folders never touch the real
/// drive root. Sets the seam for the current flow and undoes it, junctions first, on dispose.</summary>
internal sealed class FakeSystemDrive : IDisposable
{
    private readonly List<string> _junctions = [];

    public string Root { get; } = Path.Combine(Path.GetTempPath(), "wu-driver-root-" + Guid.NewGuid().ToString("N")[..8]);

    public string Outside { get; } = Path.Combine(Path.GetTempPath(), "wu-driver-outside-" + Guid.NewGuid().ToString("N")[..8]);

    public FakeSystemDrive()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Outside);
        CleanupSafety.SystemDriveRootForTest.Value = Root;
        CleanupSafety.FolderOwnerForTest.Value = _ => InstallerOwner;
    }

    /// <summary>The owner every folder in the fake drive counts as having unless a test says otherwise.</summary>
    public static SecurityIdentifier InstallerOwner { get; } = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>An ordinary account, as a standard user who planted a folder would own it.</summary>
    public static SecurityIdentifier PlainUser { get; } = new("S-1-5-21-1111111111-2222222222-3333333333-1001");

    /// <summary>Creates a folder below the fake root with the given files (written old, so the age rule
    /// takes them) and returns its path.</summary>
    public string Folder(string relative, params string[] files)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(path);
        foreach (var file in files)
        {
            var full = Path.Combine(path, file);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "payload");
            Age(full);
        }

        return path;
    }

    public static void Age(string file)
    {
        var old = DateTime.UtcNow.AddDays(-30);
        File.SetCreationTimeUtc(file, old);
        File.SetLastWriteTimeUtc(file, old);
    }

    public string Junction(string relative, string target)
    {
        var link = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        TestLinks.CreateJunction(link, target);
        _junctions.Add(link);
        return link;
    }

    public void Dispose()
    {
        CleanupSafety.SystemDriveRootForTest.Value = null;
        CleanupSafety.FolderOwnerForTest.Value = null;
        foreach (var link in _junctions)
        {
            if (Directory.Exists(link))
                Directory.Delete(link);
        }

        foreach (var directory in new[] { Root, Outside })
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}

/// <summary>The driver installer leftovers row empties only the known installer layouts below the vendor
/// folders of the system drive, never the vendor folder itself, a sibling or anything behind a link.</summary>
[Trait("Layer", "Integration")]
public class CleanupDriverLeftoverTests
{
    private const string TargetId = "driver-installer-leftovers";

    [Fact]
    public async Task Only_allowed_children_are_emptied_and_everything_else_stays()
    {
        using var drive = new FakeSystemDrive();
        var displayDriver = drive.Folder(@"NVIDIA\DisplayDriver", @"552.44\Win11\setup.exe", "readme.txt");
        var radeon = drive.Folder(@"AMD\Radeon-Software-24", "Setup.exe", @"Packages\a.cab");
        var intel = drive.Folder(@"Intel\gfx_win_101", "igxpin.exe", "driver.inf");
        var nvidiaShared = drive.Folder(@"NVIDIA\Shared", "keep-shared.dat");
        var intelLogs = drive.Folder(@"Intel\Logs", "keep-log.txt");
        var amdOther = drive.Folder(@"AMD\Other", "keep-other.dat");
        var noLayout = drive.Folder(@"NVIDIA\NVIDIA-empty", "readme.txt");
        var vendorLoose = Path.Combine(drive.Root, "NVIDIA", "loose-in-vendor-root.txt");
        File.WriteAllText(vendorLoose, "x");
        FakeSystemDrive.Age(vendorLoose);

        var behindLink = Path.Combine(drive.Outside, "payload.dat");
        File.WriteAllText(behindLink, "x");
        FakeSystemDrive.Age(behindLink);
        drive.Junction(@"AMD\Radeon-Link", drive.Outside);

        var young = Path.Combine(displayDriver, "just-extracted.dat");
        File.WriteAllText(young, "x");

        var target = CleanupCatalog.Build().Single(t => t.Id == TargetId);

        Assert.True(target.DriverInstallerFolders);
        Assert.True(target.NeedsElevation);
        Assert.Equal(CleanupRiskLevel.Safe, target.RiskLevel);
        Assert.Equal(
            new[] { displayDriver, radeon, intel }.OrderBy(p => p, StringComparer.OrdinalIgnoreCase),
            target.Directories.OrderBy(p => p, StringComparer.OrdinalIgnoreCase));

        // The target as the catalogue built it, plus the folders a hostile or drifted list could add: the
        // gate decides on every run, whatever the list says.
        var widened = target with
        {
            Directories = [.. target.Directories, nvidiaShared, intelLogs, amdOther, noLayout,
                Path.Combine(drive.Root, "NVIDIA"), Path.Combine(drive.Root, "AMD", "Radeon-Link"), drive.Root],
        };

        var service = new CleanupService(new LoggingService());
        await service.CleanAsync(widened, progress: null, CancellationToken.None);

        Assert.False(File.Exists(Path.Combine(displayDriver, @"552.44\Win11\setup.exe")));
        Assert.False(File.Exists(Path.Combine(displayDriver, "readme.txt")));
        Assert.False(File.Exists(Path.Combine(radeon, "Setup.exe")));
        Assert.False(File.Exists(Path.Combine(intel, "igxpin.exe")));

        Assert.True(File.Exists(young), "a file younger than the age rule stays");
        Assert.True(File.Exists(Path.Combine(nvidiaShared, "keep-shared.dat")));
        Assert.True(File.Exists(Path.Combine(intelLogs, "keep-log.txt")));
        Assert.True(File.Exists(Path.Combine(amdOther, "keep-other.dat")));
        Assert.True(File.Exists(Path.Combine(noLayout, "readme.txt")));
        Assert.True(File.Exists(vendorLoose));
        Assert.True(File.Exists(behindLink), "nothing behind a junction is touched");
        Assert.True(Directory.Exists(Path.Combine(drive.Root, "NVIDIA")));
    }

    [Fact]
    public void A_leftover_that_holds_a_protected_folder_or_lies_in_the_users_files_is_refused()
    {
        using var drive = new FakeSystemDrive();
        var holder = drive.Folder(@"AMD\Radeon-Software-24", "Setup.exe");
        var protectedInside = Path.Combine(holder, "keep");
        Directory.CreateDirectory(protectedInside);
        Assert.True(CleanupSafety.IsDriverInstallerLeftover(holder));

        CleanupSafety.CallerFoldersForRun.Value = CleanupSafety.CallerFolders.From([protectedInside], []);
        try
        {
            Assert.False(CleanupSafety.IsDriverInstallerLeftover(holder, out var reason));
            Assert.Contains("protected folder", reason);
        }
        finally
        {
            CleanupSafety.CallerFoldersForRun.Value = null;
        }

        CleanupSafety.CallerFoldersForRun.Value = CleanupSafety.CallerFolders.From([], [drive.Root]);
        try
        {
            Assert.False(CleanupSafety.IsDriverInstallerLeftover(holder, out var reason));
            Assert.Contains("user's own files", reason);
        }
        finally
        {
            CleanupSafety.CallerFoldersForRun.Value = null;
        }
    }

    [Fact]
    public async Task A_planted_vendor_folder_or_child_owned_by_another_account_is_never_emptied()
    {
        using var drive = new FakeSystemDrive();
        var plantedChild = drive.Folder(@"AMD\Radeon-Software-24", "Setup.exe", "payload.dat");
        var plantedVendor = drive.Folder(@"Intel\gfx_win_101", "igxpin.exe", "payload.dat");
        var genuine = drive.Folder(@"NVIDIA\DisplayDriver", "payload.dat");
        var vendorOfPlanted = Path.Combine(drive.Root, "Intel");
        Assert.True(CleanupSafety.IsDriverInstallerLeftover(plantedChild));
        Assert.True(CleanupSafety.IsDriverInstallerLeftover(plantedVendor));

        // The child is the user's, its vendor folder an administrator's; and the other way round.
        CleanupSafety.FolderOwnerForTest.Value = path =>
            path.Equals(plantedChild, StringComparison.OrdinalIgnoreCase) || path.Equals(vendorOfPlanted, StringComparison.OrdinalIgnoreCase)
                ? FakeSystemDrive.PlainUser
                : FakeSystemDrive.InstallerOwner;

        Assert.False(CleanupSafety.IsDriverInstallerLeftover(plantedChild, out var childReason));
        Assert.Contains("not created by an installer", childReason);
        Assert.False(CleanupSafety.IsDriverInstallerLeftover(plantedVendor, out var vendorReason));
        Assert.Contains("not created by an installer", vendorReason);
        Assert.True(CleanupSafety.IsDriverInstallerLeftover(genuine));
        Assert.Equal([genuine], CleanupSafety.FindDriverInstallerLeftovers());

        var target = CleanupCatalog.Build().Single(t => t.Id == TargetId);
        var widened = target with { Directories = [plantedChild, plantedVendor, genuine] };
        await new CleanupService(new LoggingService()).CleanAsync(widened, progress: null, CancellationToken.None);

        Assert.True(File.Exists(Path.Combine(plantedChild, "payload.dat")));
        Assert.True(File.Exists(Path.Combine(plantedVendor, "payload.dat")));
        Assert.False(File.Exists(Path.Combine(genuine, "payload.dat")));
    }

    [Fact]
    public void The_installer_accounts_are_administrators_system_and_trusted_installer_only()
    {
        Assert.True(CleanupSafety.IsInstallerOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)));
        Assert.True(CleanupSafety.IsInstallerOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)));
        Assert.True(CleanupSafety.IsInstallerOwner(
            new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464")));
        Assert.False(CleanupSafety.IsInstallerOwner(FakeSystemDrive.PlainUser));
        Assert.False(CleanupSafety.IsInstallerOwner(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)));
        Assert.False(CleanupSafety.IsInstallerOwner(new SecurityIdentifier(WellKnownSidType.WorldSid, null)));
    }

    [Fact]
    public void A_folder_the_current_user_created_is_refused_by_its_real_owner()
    {
        var self = WindowsIdentity.GetCurrent().Owner;
        if (self is null || CleanupSafety.IsInstallerOwner(self))
            return; // an elevated run owns what it creates as an administrator; nothing to prove here

        using var drive = new FakeSystemDrive();
        var folder = drive.Folder(@"AMD\Radeon-Software-24", "Setup.exe");
        CleanupSafety.FolderOwnerForTest.Value = null;

        Assert.False(CleanupSafety.IsDriverInstallerLeftover(folder, out var reason));
        Assert.Contains("not created by an installer", reason);
    }

    [Fact]
    public void The_catalogue_row_offers_nothing_when_no_vendor_folder_exists()
    {
        using var drive = new FakeSystemDrive();

        var target = CleanupCatalog.Build().Single(t => t.Id == TargetId);

        Assert.Empty(target.Directories);
    }
}

using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The service writes as SYSTEM into ProgramData, where any user can create folders. A level a user made first, or a
/// junction in its place, must stop every write. A temp root stands in for ProgramData through the staging seam.
/// </summary>
[Trait("Layer", "Integration")]
[Collection("DriverStaging")]
public sealed class ServiceFolderTrustTests : IDisposable
{
    private static readonly SecurityIdentifier UsersSid = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier AdminsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);

    private readonly string _root = Path.Combine(TestTempRun.Shared.Root, "wu-servicefolders-" + Guid.NewGuid());

    public ServiceFolderTrustTests()
    {
        Directory.CreateDirectory(_root);
        DriverBackupStaging.ProgramDataRootOverride = _root;
    }

    public void Dispose()
    {
        DriverBackupStaging.ProgramDataRootOverride = null;
        DriverBackupStaging.TokenOwnerOverride = null;
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    [Fact]
    public void A_missing_tree_is_created_level_by_level_and_accepted()
    {
        var folders = ServiceFolders.Default();

        Assert.True(folders.EnsureLogs());
        Assert.True(Directory.Exists(Path.Combine(_root, "UltimateUpdater", "service", "logs")));
        Assert.True(folders.EnsureUsers());
        Assert.True(Directory.Exists(Path.Combine(_root, "UltimateUpdater", "service", "users")));
    }

    [Fact]
    public void A_pre_created_level_owned_by_someone_else_is_refused_and_nothing_is_written_below_it()
    {
        var appRoot = Path.Combine(_root, "UltimateUpdater");
        Directory.CreateDirectory(appRoot);

        var owner = new DirectoryInfo(appRoot).GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        if (owner is null || owner.Equals(AdminsSid) || owner.Equals(SystemSid))
            return;

        // the real owner is an ordinary account here, which production rules never trust
        DriverBackupStaging.TokenOwnerOverride = UsersSid;
        var folders = ServiceFolders.Default();

        Assert.False(folders.EnsureLogs());
        Assert.False(folders.EnsureRoot());
        Assert.False(new ServiceStateStore(folders, ServiceLog.Silent).Save(new ServiceState()));
        Assert.Empty(Directory.GetFileSystemEntries(appRoot));
    }

    [Fact]
    public void A_junction_in_place_of_a_level_is_refused_and_its_target_stays_empty()
    {
        var elsewhere = Path.Combine(TestTempRun.Shared.Root, "wu-servicefolders-target-" + Guid.NewGuid());
        Directory.CreateDirectory(elsewhere);
        var appRoot = Path.Combine(_root, "UltimateUpdater");
        TestLinks.CreateJunction(appRoot, elsewhere);

        try
        {
            var folders = ServiceFolders.Default();

            Assert.False(folders.EnsureLogs());
            Assert.False(new ServiceStateStore(folders, ServiceLog.Silent).Save(new ServiceState()));
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        }
        finally
        {
            try { Directory.Delete(appRoot); } catch { }
            try { Directory.Delete(elsewhere, recursive: true); } catch { }
        }
    }

    [Fact]
    public void An_install_finds_a_missing_root_or_one_the_service_made_itself_usable()
    {
        var folders = ServiceFolders.Default();
        Assert.True(ServiceWorker.ProgramDataRootIsUsable(folders));

        Assert.True(folders.EnsureRoot());
        Assert.True(ServiceWorker.ProgramDataRootIsUsable(folders));
    }

    [Fact]
    public void An_install_reports_a_root_another_account_made_and_creates_nothing_in_it()
    {
        var appRoot = Path.Combine(_root, "UltimateUpdater");
        Directory.CreateDirectory(appRoot);

        var owner = new DirectoryInfo(appRoot).GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        if (owner is null || owner.Equals(AdminsSid) || owner.Equals(SystemSid))
            return;

        DriverBackupStaging.TokenOwnerOverride = UsersSid;

        Assert.False(ServiceWorker.ProgramDataRootIsUsable(ServiceFolders.Default()));
        Assert.Empty(Directory.GetFileSystemEntries(appRoot));
    }

    [Fact]
    public void An_install_reports_a_junction_in_place_of_the_root()
    {
        var elsewhere = Path.Combine(TestTempRun.Shared.Root, "wu-servicefolders-target-" + Guid.NewGuid());
        Directory.CreateDirectory(elsewhere);
        var appRoot = Path.Combine(_root, "UltimateUpdater");
        TestLinks.CreateJunction(appRoot, elsewhere);

        try
        {
            Assert.False(ServiceWorker.ProgramDataRootIsUsable(ServiceFolders.Default()));
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        }
        finally
        {
            try { Directory.Delete(appRoot); } catch { }
            try { Directory.Delete(elsewhere, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData(ServiceWorker.UntrustedRootError, "ServiceInstallRootUntrusted")]
    [InlineData("the app is not installed under Program Files", "ServiceInstallFailed")]
    [InlineData(null, "ServiceInstallFailed")]
    public void A_failed_install_shows_the_named_message_only_for_the_untrusted_root(string? error, string key)
    {
        Assert.Equal(key, ServiceSetup.InstallFailureKey(error));
    }

    [Fact]
    public void The_untrusted_root_message_names_the_real_folder_in_every_language()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UltimateUpdater.slnx")))
            directory = directory.Parent;
        Assert.NotNull(directory);

        var files = Directory.GetFiles(Path.Combine(directory!.FullName, "src", "UltimateUpdater", "Resources"), "Strings*.resx");
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var value = System.Xml.Linq.XDocument.Load(file).Root!.Elements("data")
                .Single(e => e.Attribute("name")!.Value == "ServiceInstallRootUntrusted").Element("value")!.Value;
            Assert.Contains("{0}", value);
            Assert.DoesNotContain("ProgramData", value);
        }

        var folder = ServiceSetup.UntrustedRootFolder();
        Assert.True(Path.IsPathRooted(folder));
        Assert.EndsWith("UltimateUpdater", folder);
    }

    [Fact]
    public void The_state_is_written_atomically_read_back_and_an_oversized_file_counts_as_empty()
    {
        var folders = ServiceFolders.Default();
        var store = new ServiceStateStore(folders, ServiceLog.Silent);
        var state = new ServiceState { LastWake = { ["S-1-5-21-1"] = new() { ["scan"] = new DateTimeOffset(2026, 3, 2, 8, 0, 0, TimeSpan.Zero) } } };

        Assert.True(store.Save(state));
        Assert.Equal(state.LastWake["S-1-5-21-1"]["scan"], store.Load().LastWake["S-1-5-21-1"]["scan"]);
        Assert.Empty(Directory.GetFiles(folders.Root, "*.tmp"));

        File.WriteAllBytes(folders.StatePath, new byte[ServiceFolders.MaxStateBytes + 1]);
        Assert.Empty(store.Load().LastWake);
    }
}

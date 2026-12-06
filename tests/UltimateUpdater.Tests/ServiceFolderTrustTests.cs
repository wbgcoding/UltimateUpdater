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

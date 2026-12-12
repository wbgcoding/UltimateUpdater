using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The protected per-account config on disk: written only through the worker's path, read only when the file is
/// trustworthy. A temp root stands in for ProgramData through the staging seam.
/// </summary>
[Trait("Layer", "Integration")]
[Collection("DriverStaging")]
public sealed class ServiceConfigAclTests : IDisposable
{
    private const string SidOne = "S-1-5-21-1004336348-1177238915-682003330-1001";
    private const string SidTwo = "S-1-5-21-1004336348-1177238915-682003330-1002";

    private static readonly SecurityIdentifier UsersSid = new(WellKnownSidType.BuiltinUsersSid, null);
    private static readonly SecurityIdentifier AdminsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier EveryoneSid = new(WellKnownSidType.WorldSid, null);

    private const FileSystemRights WriteRights =
        FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
        | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.WriteExtendedAttributes;

    private readonly string _root = Path.Combine(TestTempRun.Shared.Root, "wu-serviceconfig-" + Guid.NewGuid());
    private readonly ServiceFolders _folders;

    public ServiceConfigAclTests()
    {
        Directory.CreateDirectory(_root);
        DriverBackupStaging.ProgramDataRootOverride = _root;
        _folders = ServiceFolders.Default();
    }

    public void Dispose()
    {
        DriverBackupStaging.ProgramDataRootOverride = null;
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static IReadOnlySet<string> AdminRows() => new HashSet<string> { "windows-temp" };

    private ServiceConfigStore Store() => new(_folders, ServiceLog.Silent, AdminRows);

    private static ServiceConfig Config() => new()
    {
        Jobs = [new ServiceJob { JobId = "scan", Schedule = new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 8 } }],
        AdminScope = new ServiceAdminScope { Updates = true, CleanupRowIds = ["windows-temp"] },
    };

    private string FileOf(string sid) => Path.Combine(_folders.Users, sid + ".json");

    [Fact]
    public void A_written_config_comes_back_for_its_account_only()
    {
        Assert.True(Store().Write(SidOne, Config(), out var error), error);

        var all = Store().LoadAll();

        var only = Assert.Single(all);
        Assert.Equal(SidOne, only.Sid);
        Assert.Equal("scan", Assert.Single(only.Config.Jobs).JobId);
        Assert.True(only.Config.AdminScope.Updates);
        Assert.Single(Store().LoadAllReadOnly());
        Assert.NotNull(Store().LoadOneReadOnly(SidOne));
        Assert.Null(Store().LoadOneReadOnly(SidTwo));
    }

    /// <summary>An account without a config file has no config; the log must not call the missing file a link.</summary>
    [Fact]
    public void A_missing_config_reads_as_none_without_a_warning()
    {
        Assert.True(Store().Write(SidOne, Config(), out var error), error);
        var lines = new List<string>();
        var store = new ServiceConfigStore(_folders, new ServiceLog(new LoggingService(lines.Add)), AdminRows);

        Assert.Null(store.LoadOneReadOnly(SidTwo));

        Assert.DoesNotContain(lines, line => line.Contains(SidTwo, StringComparison.Ordinal));
    }

    [Fact]
    public void A_rewrite_replaces_the_file_and_leaves_no_temp_file_behind()
    {
        Assert.True(Store().Write(SidOne, Config(), out _));
        var second = Config();
        second.StartupDelayMinutes = 30;
        Assert.True(Store().Write(SidOne, second, out _));

        Assert.Equal(30, Assert.Single(Store().LoadAll()).Config.StartupDelayMinutes);
        Assert.Equal([SidOne + ".json"], Directory.GetFiles(_folders.Users).Select(Path.GetFileName));
    }

    [Fact]
    public void After_a_write_only_administrators_and_system_can_change_the_file_and_it_is_protected()
    {
        Assert.True(Store().Write(SidOne, Config(), out _));

        var security = new FileInfo(FileOf(SidOne)).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);

        var allowed = new HashSet<SecurityIdentifier> { AdminsSid, SystemSid };
        if (DriverBackupStaging.ExtraTrustedOwner() is { } testOwner)
            allowed.Add(testOwner);

        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow || (rule.FileSystemRights & WriteRights) == 0)
                continue;

            var who = (SecurityIdentifier)rule.IdentityReference;
            Assert.DoesNotContain(who, new[] { UsersSid, EveryoneSid });
            Assert.Contains(who, allowed);
        }

        Assert.Contains(
            security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(),
            rule => rule.IdentityReference.Equals(AdminsSid) && rule.FileSystemRights.HasFlag(FileSystemRights.FullControl));
    }

    [Fact]
    public void A_file_whose_name_is_not_an_account_id_is_skipped()
    {
        Assert.True(Store().Write(SidOne, Config(), out _));
        File.WriteAllBytes(Path.Combine(_folders.Users, "notes.json"), ServiceConfigValidator.Serialize(Config()));
        File.WriteAllBytes(Path.Combine(_folders.Users, SidTwo + ".txt"), ServiceConfigValidator.Serialize(Config()));

        Assert.Equal([SidOne], Store().LoadAll().Select(user => user.Sid));
    }

    [Fact]
    public void An_oversized_file_is_skipped()
    {
        Assert.True(Store().Write(SidOne, Config(), out _));
        File.WriteAllText(FileOf(SidTwo), "{\"schema\":1}" + new string(' ', ServiceConfig.MaxBytes), Encoding.UTF8);

        Assert.Equal([SidOne], Store().LoadAll().Select(user => user.Sid));
    }

    [Fact]
    public void A_file_with_an_unknown_job_or_a_non_admin_cleanup_row_is_skipped()
    {
        Assert.True(Store().Write(SidOne, Config(), out _));

        var unknownJob = Config();
        unknownJob.Jobs[0].JobId = "run-anything";
        File.WriteAllBytes(FileOf(SidTwo), ServiceConfigValidator.Serialize(unknownJob));
        Assert.Equal([SidOne], Store().LoadAll().Select(user => user.Sid));

        var userRow = Config();
        userRow.AdminScope.CleanupRowIds = ["user-temp"];
        File.WriteAllBytes(FileOf(SidTwo), ServiceConfigValidator.Serialize(userRow));
        Assert.Equal([SidOne], Store().LoadAll().Select(user => user.Sid));
    }

    [Fact]
    public void A_write_the_validator_refuses_never_reaches_the_disk()
    {
        var payload = JsonDocument.Parse("{\"schema\":1,\"jobs\":[{\"jobId\":\"evil\"}]}").RootElement;

        Assert.False(ServiceConfigWorker.TryApply(payload, new LoggingService(), _folders, SidOne, AdminRows, out var error));
        Assert.NotNull(error);
        Assert.False(File.Exists(FileOf(SidOne)));
    }

    [Fact]
    public void The_job_is_stored_under_the_workers_own_account()
    {
        var payload = JsonSerializer.SerializeToElement(Config(), ServiceConfigValidator.Json);

        Assert.True(ServiceConfigWorker.TryApply(payload, new LoggingService(), _folders, SidOne, AdminRows, out var error), error);

        Assert.True(File.Exists(FileOf(SidOne)));
        Assert.False(File.Exists(FileOf(SidTwo)));
    }

    [Fact]
    public void An_empty_config_removes_only_the_own_file()
    {
        Assert.True(Store().Write(SidOne, Config(), out _));
        Assert.True(Store().Write(SidTwo, Config(), out _));

        var empty = JsonSerializer.SerializeToElement(new ServiceConfig(), ServiceConfigValidator.Json);
        Assert.True(ServiceConfigWorker.TryApply(empty, new LoggingService(), _folders, SidOne, AdminRows, out var error), error);

        Assert.False(File.Exists(FileOf(SidOne)));
        Assert.True(File.Exists(FileOf(SidTwo)));
    }

    [Fact]
    public void A_level_that_is_a_junction_stops_the_write()
    {
        var elsewhere = Path.Combine(TestTempRun.Shared.Root, "wu-serviceconfig-target-" + Guid.NewGuid());
        Directory.CreateDirectory(elsewhere);
        try
        {
            Directory.CreateDirectory(Path.Combine(_root, "UltimateUpdater"));
            TestLinks.CreateJunction(Path.Combine(_root, "UltimateUpdater", "service"), elsewhere);

            Assert.False(Store().Write(SidOne, Config(), out _));
            Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
            Assert.Empty(Store().LoadAllReadOnly());
        }
        finally
        {
            try { Directory.Delete(Path.Combine(_root, "UltimateUpdater", "service")); } catch { }
            try { Directory.Delete(elsewhere, recursive: true); } catch { }
        }
    }

    [Fact]
    public void The_read_only_load_never_creates_a_folder()
    {
        Assert.Empty(Store().LoadAllReadOnly());
        Assert.False(Directory.Exists(Path.Combine(_root, "UltimateUpdater")));
    }
}

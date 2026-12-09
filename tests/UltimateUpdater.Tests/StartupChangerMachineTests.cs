using System.Text.Json;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

/// <summary>The machine route of StartupChanger against a fake admin helper; the keys read are the real HKLM ones.</summary>
[Trait("Layer", "Integration")]
public sealed class StartupChangerMachineTests : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _folder = Directory.CreateTempSubdirectory("wu-startup-machine-").FullName;
    private readonly List<IReadOnlyList<string>> _backups = [];
    private bool _backupSucceeds = true;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class FakeAdmin : IStartupAdminHost
    {
        public bool WasDeclined { get; set; }
        public bool Runs { get; set; } = true;
        public List<(string Kind, string Payload, bool Exclusive, ElevationSummary? Summary)> Sent { get; } = [];
        public List<string> Answers { get; } = [];

        public Task<bool> RunAsync(string kind, object payload, Func<string, bool> onLine, bool exclusive,
            ElevationSummary? summary, CancellationToken cancellationToken)
        {
            Sent.Add((kind, JsonSerializer.Serialize(payload, Json), exclusive, summary));
            if (!Runs)
                return Task.FromResult(false);

            foreach (var line in Answers)
                onLine(line);

            onLine("""{"type":"done"}""");
            return Task.FromResult(true);
        }
    }

    private StartupChanger Changer(FakeAdmin admin) => new(new LoggingService(), new StartupChangerOptions
    {
        Admin = admin,
        Backup = FakeBackup,
        BackupValues = FakeBackup,
    });

    private Task<RegistryBackupService.RegistryBackupResult?> FakeBackup(IReadOnlyList<string> roots, CancellationToken token)
    {
        _backups.Add(roots);
        return Task.FromResult<RegistryBackupService.RegistryBackupResult?>(
            _backupSucceeds ? new RegistryBackupService.RegistryBackupResult("backup.reg", roots) : null);
    }

    private static string Result(int index, bool success, string? detail = null) =>
        JsonSerializer.Serialize(new InstallProgressMessage
        {
            Type = "result", SourceId = StartupWorker.SourceId, ItemId = index.ToString(), Success = success,
            Error = success ? null : StartupWorker.FailedKey, Detail = detail,
        }, Json);

    private static StartupChangeRequest Switch(string name) => StartupChanger.SwitchRequest(new StartupEntry
    {
        Kind = StartupKind.App, Location = StartupLocation.RunMachine, Scope = StartupScope.Machine, Name = name, DisplayName = name,
    }, enabled: false)!;

    [Fact]
    public async Task The_job_is_sent_exclusive_with_a_summary_and_each_answer_maps_to_its_item()
    {
        var admin = new FakeAdmin();
        admin.Answers.AddRange([Result(1, success: false, "no-such-entry"), Result(0, success: true)]);

        var result = await Changer(admin).ApplyAdminAsync([Switch("A"), Switch("B")]);

        Assert.Equal(StartupAdminOutcome.SomeFailed, result.Outcome);
        Assert.True(result.Items[0].Success);
        Assert.Equal("no-such-entry", result.Items[1].Detail);
        var sent = admin.Sent.Single();
        Assert.Equal(StartupWorker.ChangeKind, sent.Kind);
        Assert.True(sent.Exclusive);
        Assert.Equal(2, sent.Summary!.AutostartChanges);
        Assert.Equal(StartupWorker.FailedKey, result.MessageKey);
    }

    [Fact]
    public async Task An_item_without_an_answer_counts_as_failed()
    {
        var admin = new FakeAdmin();
        admin.Answers.Add(Result(0, success: true));

        var result = await Changer(admin).ApplyAdminAsync([Switch("A"), Switch("B")]);

        Assert.Equal(StartupAdminOutcome.SomeFailed, result.Outcome);
        Assert.Equal("no-answer", result.Items[1].Detail);
    }

    [Fact]
    public async Task A_declined_prompt_is_told_apart_from_a_broken_session()
    {
        var declined = await Changer(new FakeAdmin { Runs = false, WasDeclined = true }).ApplyAdminAsync([Switch("A")]);
        var broken = await Changer(new FakeAdmin { Runs = false }).ApplyAdminAsync([Switch("A")]);

        Assert.Equal(StartupAdminOutcome.Declined, declined.Outcome);
        Assert.Equal("AutostartNeedsAdminCancelled", declined.MessageKey);
        Assert.Equal(StartupAdminOutcome.Failed, broken.Outcome);
    }

    [Fact]
    public async Task Without_an_undo_copy_of_the_approval_key_nothing_is_sent()
    {
        var admin = new FakeAdmin();
        _backupSucceeds = false;

        var result = await Changer(admin).ApplyAdminAsync([Switch("A")]);

        Assert.Equal(StartupAdminOutcome.Failed, result.Outcome);
        Assert.Empty(admin.Sent);
    }

    [Fact]
    public async Task Without_an_admin_host_or_with_too_many_items_nothing_is_sent()
    {
        var none = new StartupChanger(new LoggingService(), new StartupChangerOptions());
        Assert.Equal(StartupAdminOutcome.Failed, (await none.ApplyAdminAsync([Switch("A")])).Outcome);

        var admin = new FakeAdmin();
        var many = Enumerable.Repeat(Switch("A"), StartupWorker.MaxItems + 1).ToList();
        Assert.Equal(StartupAdminOutcome.Failed, (await Changer(admin).ApplyAdminAsync(many)).Outcome);
        Assert.Empty(admin.Sent);
    }

    [Fact]
    public void A_service_change_backs_up_the_numbered_control_set_key_of_that_service_only_when_it_exists()
    {
        var roots = StartupChanger.UndoRoots(
        [
            new StartupChangeRequest { Action = StartupChangeRequest.ServiceStartType, Name = "Dnscache", StartType = "Manual" },
            new StartupChangeRequest { Action = StartupChangeRequest.ServiceStartType, Name = "WuNoSuchService", StartType = "Manual" },
            new StartupChangeRequest { Action = StartupChangeRequest.ServiceStart, Name = "Dnscache" },
            new StartupChangeRequest { Action = StartupChangeRequest.TaskEnabled, Path = @"\Vendor\X", Enabled = false },
        ]);

        using var select = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\Select");
        var current = (int)select!.GetValue("Current")!;
        Assert.Equal([$@"HKLM\SYSTEM\ControlSet{current:000}\Services\Dnscache"], roots);
    }

    [Fact]
    public async Task The_real_backup_service_skips_the_current_control_set_link_but_exports_the_numbered_key()
    {
        var backupFolder = Path.Combine(_folder, "undo");
        var log = new List<string>();
        var logging = new LoggingService(log.Add);

        // The reason the numbered key is used: the backup never reads through the CurrentControlSet link.
        Assert.Null(await RegistryBackupService.BackupRootsBeforeWriteAsync(
            [@"HKLM\SYSTEM\CurrentControlSet\Services\Dnscache"], backupFolder, 3, logging, CancellationToken.None));

        var roots = StartupChanger.UndoRoots(
            [new StartupChangeRequest { Action = StartupChangeRequest.ServiceStartType, Name = "Dnscache", StartType = "Manual" }]);
        var result = await RegistryBackupService.BackupRootsBeforeWriteAsync(
            roots, backupFolder, 3, logging, CancellationToken.None, valuesOnly: true);

        Assert.True(result is not null, string.Join(" | ", log) + " roots: " + string.Join(",", roots));
        Assert.Contains("Dnscache", File.ReadAllText(result.Path));
    }

    [Fact]
    public async Task A_key_the_backup_skipped_stops_the_job_even_when_another_key_was_saved()
    {
        var admin = new FakeAdmin();
        var changer = new StartupChanger(new LoggingService(), new StartupChangerOptions
        {
            Admin = admin,
            Backup = (roots, _) => Task.FromResult<RegistryBackupService.RegistryBackupResult?>(
                new RegistryBackupService.RegistryBackupResult("backup.reg", [roots[0]])),
            BackupValues = (roots, _) => Task.FromResult<RegistryBackupService.RegistryBackupResult?>(
                new RegistryBackupService.RegistryBackupResult("backup.reg", [])),
        });
        var service = new StartupChangeRequest { Action = StartupChangeRequest.ServiceStartType, Name = "Dnscache", StartType = "Manual" };

        var result = await changer.ApplyAdminAsync([Switch("A"), service]);

        Assert.Equal(StartupAdminOutcome.Failed, result.Outcome);
        Assert.Empty(admin.Sent);
    }
}

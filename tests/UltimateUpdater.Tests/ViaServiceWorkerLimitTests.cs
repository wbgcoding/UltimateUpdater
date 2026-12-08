using System.IO;
using System.Text;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Services.Sources.Windows;

namespace UltimateUpdater.Tests;

/// <summary>
/// A worker the service starts has no consent prompt in front of it, so everything reachable from the pipe must hold
/// against a hostile process of the same user: only administrator sources are listed, the wire never supplies a
/// version or a pin, ignored packages stay out, and an elevated Python never loads the user's site.
/// </summary>
public class ViaServiceWorkerLimitTests
{
    private sealed class ListingSource(string id, params UpdateItem[] found) : IUpdateSource
    {
        public int Scans { get; private set; }

        public string Id => id;

        public UpdateCategory Category => UpdateCategory.Software;

        public SourceTier Tier => SourceTier.A;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public async IAsyncEnumerable<UpdateItem> ScanAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Scans++;
            await Task.CompletedTask;
            foreach (var item in found)
                yield return item;
        }

        public Task InstallAsync(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static UpdateItem Own(string sourceId, string id, string installed = "1.0", string available = "2.0", string? wingetSource = null) => new()
    {
        Id = id,
        SourceId = sourceId,
        Category = UpdateCategory.Software,
        Name = id,
        InstalledVersion = installed,
        AvailableVersion = available,
        Meta = wingetSource is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { [WingetSource.SourceMetaKey] = wingetSource },
    };

    private static InstallJobItem Wire(string sourceId, string id) => new() { SourceId = sourceId, ItemId = id, Name = id };

    private static Task<List<InstallJobItem>> Limit(IReadOnlyList<InstallJobItem> items, IReadOnlyList<IUpdateSource> sources, ServiceAdminScope? scope = null) =>
        ElevatedWorker.LimitItemsAsync(items, sources, scope ?? new ServiceAdminScope { Updates = true }, new LoggingService(), CancellationToken.None);

    [Fact]
    public async Task A_source_that_needs_no_administrator_rights_is_never_scanned_by_the_worker()
    {
        var pip = new ListingSource("pip", Own("pip", "black"));
        var winget = new ListingSource("winget", Own("winget", "Git.Git"));

        var kept = await Limit([Wire("pip", "black"), Wire("winget", "Git.Git")], [pip, winget]);

        Assert.Equal(0, pip.Scans);
        Assert.Equal(1, winget.Scans);
        Assert.Equal(["Git.Git"], kept.Select(item => item.ItemId));
    }

    [Fact]
    public async Task The_versions_and_the_source_come_from_the_workers_own_listing_never_from_the_wire()
    {
        var winget = new ListingSource("winget", Own("winget", "Git.Git", installed: "2.54.0", available: "2.55.0", wingetSource: "winget"));
        var wire = new InstallJobItem
        {
            SourceId = "winget",
            ItemId = "Git.Git",
            Name = "Git",
            InstalledVersion = "9.9",
            AvailableVersion = "0.0.1",
            PackageSource = "evil",
        };

        var kept = Assert.Single(await Limit([wire], [winget]));

        Assert.Equal("2.55.0", kept.AvailableVersion);
        Assert.Equal("2.54.0", kept.InstalledVersion);
        Assert.Equal("winget", kept.PackageSource);
        Assert.Null(kept.PinnedVersion);
        Assert.Null(kept.Scope);
    }

    [Fact]
    public async Task A_downgrade_attempt_with_a_pinned_version_is_refused()
    {
        var winget = new ListingSource("winget", Own("winget", "Git.Git"));
        var downgrade = new InstallJobItem { SourceId = "winget", ItemId = "Git.Git", Name = "Git", PinnedVersion = "1.0.0" };
        var scoped = new InstallJobItem { SourceId = "winget", ItemId = "Git.Git", Name = "Git", Scope = InstallScopes.Machine };

        Assert.Empty(await Limit([downgrade], [winget]));
        Assert.Empty(await Limit([scoped], [winget]));
    }

    [Fact]
    public async Task An_item_the_worker_did_not_list_is_dropped_and_a_repeated_one_is_taken_once()
    {
        var winget = new ListingSource("winget", Own("winget", "Git.Git"));

        var kept = await Limit([Wire("winget", "Other.Thing"), Wire("winget", "Git.Git"), Wire("winget", "Git.Git")], [winget]);

        Assert.Equal(["Git.Git"], kept.Select(item => item.ItemId));
    }

    [Theory]
    [InlineData("winget:Git.Git")]
    [InlineData("winget:Git.Git@2.0")]
    public async Task A_package_the_user_ignored_or_snoozed_is_not_installed(string key)
    {
        var winget = new ListingSource("winget", Own("winget", "Git.Git"), Own("winget", "Other.Thing"));
        var scope = new ServiceAdminScope { Updates = true, ExcludedKeys = [key] };

        var kept = await Limit([Wire("winget", "Git.Git"), Wire("winget", "Other.Thing")], [winget], scope);

        Assert.Equal(["Other.Thing"], kept.Select(item => item.ItemId));
    }

    [Fact]
    public async Task An_ignored_version_that_is_not_the_offered_one_does_not_hold_the_package_back()
    {
        var winget = new ListingSource("winget", Own("winget", "Git.Git", available: "3.0"));
        var scope = new ServiceAdminScope { Updates = true, ExcludedKeys = ["winget:Git.Git@2.0"] };

        Assert.Single(await Limit([Wire("winget", "Git.Git")], [winget], scope));
    }

    [Fact]
    public async Task The_install_worker_refuses_a_pinned_item_when_it_runs_for_the_service()
    {
        var buffer = new MemoryStream();
        var writer = new StreamWriter(buffer, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        var winget = new ListingSource("winget", Own("winget", "Git.Git"));
        var job = new InstallJob
        {
            Items = [new InstallJobItem { SourceId = "winget", ItemId = "Git.Git", Name = "Git", PinnedVersion = "1.0.0" }],
        };

        var before = ElevatedWorker.ViaServiceScope;
        ElevatedWorker.ViaServiceScope = new ServiceAdminScope { Updates = true };
        try
        {
            await InstallWorker.RunJobAsync(job, writer, "job1", new LoggingService(), CancellationToken.None, [winget]);
        }
        finally
        {
            ElevatedWorker.ViaServiceScope = before;
        }

        buffer.Position = 0;
        var output = new StreamReader(buffer).ReadToEnd();
        Assert.Contains("\"success\":false", output);
        Assert.Contains("not allowed here", output);
    }

    private static readonly IReadOnlySet<string> AdminRows = new HashSet<string>();

    private static AutomationSettings AutomaticUpdates() => new()
    {
        BackgroundTasks = true,
        Update = new AutoUpdateSettings { Enabled = true, Mode = AutomationMode.Automatic, Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily } },
    };

    [Fact]
    public void The_ignored_packages_of_admin_sources_travel_in_the_protected_config()
    {
        var config = ServiceConfigBuilder.Build(
            AutomaticUpdates(), false, _ => AdminRows, AdminRows,
            ["winget:Git.Git", "pip:black", "winget:Vendor.App@2.0", "winget:Git.Git", "garbage"]);

        Assert.True(config.AdminScope.Updates);
        Assert.Equal(["winget:Git.Git", "winget:Vendor.App@2.0"], config.AdminScope.ExcludedKeys);
        Assert.True(ServiceConfigValidator.TryValidate(config, () => AdminRows, out _));
    }

    [Fact]
    public void A_list_the_config_cannot_carry_whole_turns_the_unattended_admin_updates_off()
    {
        var tooMany = Enumerable.Range(0, ServiceConfigValidator.MaxExcludedKeys + 1).Select(n => $"winget:Pkg.N{n}");
        var tooLong = new[] { "winget:" + new string('a', ServiceConfigValidator.MaxExcludedKeyLength) };

        Assert.False(ServiceConfigBuilder.Build(AutomaticUpdates(), false, _ => AdminRows, AdminRows, tooMany).AdminScope.Updates);
        Assert.False(ServiceConfigBuilder.Build(AutomaticUpdates(), false, _ => AdminRows, AdminRows, tooLong).AdminScope.Updates);
    }

    [Fact]
    public void Without_the_update_scope_no_ignored_package_enters_the_config()
    {
        var automation = AutomaticUpdates();
        automation.Update.Mode = AutomationMode.Ask;

        var config = ServiceConfigBuilder.Build(automation, false, _ => AdminRows, AdminRows, ["winget:Git.Git"]);

        Assert.Empty(config.AdminScope.ExcludedKeys);
    }

    [Fact]
    public void The_validator_refuses_a_malformed_ignored_list()
    {
        foreach (var keys in new[] { new List<string> { "" }, [new string('x', ServiceConfigValidator.MaxExcludedKeyLength + 1)] })
        {
            var config = new ServiceConfig { AdminScope = new ServiceAdminScope { Updates = true, ExcludedKeys = keys } };
            Assert.False(ServiceConfigValidator.TryValidate(config, () => AdminRows, out _));
        }
    }

    [Fact]
    public void The_ignored_keys_of_the_settings_are_the_excludes_and_the_snoozes_not_yet_due()
    {
        var now = DateTimeOffset.UtcNow;
        var settings = new AppSettings { Excludes = ["winget:A"] };
        settings.Snoozed["winget:B"] = now.AddDays(1);
        settings.Snoozed["winget:C"] = now.AddDays(-1);

        Assert.Equal(["winget:A", "winget:B"], ServiceConfigWriter.IgnoredKeys(settings, now).Order());
    }

    [Fact]
    public void A_package_marked_never_update_automatically_is_left_out_of_the_service_scope()
    {
        var settings = new AppSettings();
        settings.Automation.Update.ExcludedKeys.Add("winget:Never");

        Assert.Contains("winget:Never", ServiceConfigWriter.IgnoredKeys(settings, DateTimeOffset.UtcNow));
    }
}

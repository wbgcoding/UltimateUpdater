using Microsoft.Win32;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

/// <summary>
/// StartupGuard with the real StartupChanger on an alternate HKCU subkey and a temp state file; nothing real is
/// touched. The entries come from a fake reader, so the pass sees exactly what the test says is on the machine.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class StartupGuardTests : IDisposable
{
    private const string ApprovedRun = StartupAppReader.ApprovedRoot + @"\Run";
    private const string ApprovedFolder = StartupAppReader.ApprovedRoot + @"\StartupFolder";

    private readonly string _rootPath = @"Software\wu-test-guard-" + Guid.NewGuid().ToString("N");
    private readonly string _folder = Directory.CreateTempSubdirectory("wu-startup-").FullName;
    private readonly LoggingService _logging;
    private readonly List<string> _log = [];
    private readonly AutomationStateStore _state;
    private readonly string _statePath;
    private readonly DateTime _now = new(2026, 12, 9, 10, 30, 0, DateTimeKind.Utc);

    public StartupGuardTests()
    {
        _logging = new LoggingService(_log.Add);
        _statePath = Path.Combine(_folder, "automation-state.json");
        _state = new AutomationStateStore(_logging, _statePath);
    }

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_rootPath, throwOnMissingSubKey: false);
        Directory.Delete(_folder, recursive: true);
    }

    private StartupChanger Changer() => new(_logging, new StartupChangerOptions
    {
        UserRootPath = _rootPath,
        UserStartupFolder = _folder,
        UtcNow = () => _now,
    });

    private StartupGuard Guard(params StartupEntry[] entries) =>
        new(_logging, _state, _ => entries, Changer().SetEnabled);

    private static StartupEntry Entry(
        string name, bool enabled, StartupLocation location = StartupLocation.RunUser,
        StartupScope scope = StartupScope.User, string? exe = @"C:\Apps\Discord\Update.exe") => new()
    {
        Kind = StartupKind.App,
        Location = location,
        Scope = scope,
        Name = name,
        DisplayName = name,
        ExecutablePath = exe,
        Enabled = enabled,
    };

    private static StartupPin Pin(string name, StartupLocation location = StartupLocation.RunUser, string? exe = null) => new()
    {
        Location = location.ToString(),
        Name = name,
        ExecutablePath = exe,
    };

    private byte[]? Approval(string subKey, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_rootPath + @"\" + subKey);
        return key?.GetValue(name) as byte[];
    }

    [Fact]
    public void An_enabled_pinned_entry_is_switched_off_and_counted()
    {
        var pin = Pin("Discord");

        var count = Guard(Entry("Discord", enabled: true)).Enforce([pin]);

        Assert.Equal(1, count);
        var value = Approval(ApprovedRun, "Discord");
        Assert.NotNull(value);
        Assert.False(StartupApprovedCodec.IsEnabled(value));
        Assert.Equal(1, _state.GetGuardEnforcements(StartupGuard.KeyOf(pin)));
        Assert.Contains(_log, line => line.Contains("kept off: Discord"));
    }

    [Fact]
    public void The_counter_key_is_the_id_of_the_entry()
    {
        Assert.Equal(Entry("Discord", enabled: true).Id, StartupGuard.KeyOf(Pin("Discord")));
    }

    [Fact]
    public void A_disabled_entry_is_left_alone_and_nothing_is_written()
    {
        var pin = Pin("Discord");

        var count = Guard(Entry("Discord", enabled: false)).Enforce([pin]);

        Assert.Equal(0, count);
        Assert.Null(Approval(ApprovedRun, "Discord"));
        Assert.Equal(0, _state.GetGuardEnforcements(StartupGuard.KeyOf(pin)));
    }

    [Fact]
    public void A_gone_entry_is_kept_pinned_and_nothing_happens()
    {
        var pin = Pin("Discord");

        var count = Guard(Entry("Other", enabled: true)).Enforce([pin]);

        Assert.Equal(0, count);
        Assert.Null(Approval(ApprovedRun, "Other"));
        Assert.Equal(0, _state.GetGuardEnforcements(StartupGuard.KeyOf(pin)));
    }

    [Fact]
    public void A_renamed_value_with_the_same_program_is_matched()
    {
        var pin = Pin("Discord", exe: @"C:\Apps\Discord\Update.exe");

        var count = Guard(Entry("Discord Updater", enabled: true)).Enforce([pin]);

        Assert.Equal(1, count);
        Assert.False(StartupApprovedCodec.IsEnabled(Approval(ApprovedRun, "Discord Updater")!));
        Assert.Equal(1, _state.GetGuardEnforcements(StartupGuard.KeyOf(pin)));
    }

    [Fact]
    public void Two_programs_that_share_a_file_name_are_never_taken_for_each_other()
    {
        // Discord and Slack both start through an Update.exe; only the full path tells them apart.
        var pin = Pin("Discord", exe: @"C:\Apps\Discord\Update.exe");
        var slack = Entry("Slack", enabled: true, exe: @"C:\Apps\Slack\Update.exe");

        var count = Guard(slack).Enforce([pin]);

        Assert.Equal(0, count);
        Assert.Null(Approval(ApprovedRun, "Slack"));
        Assert.Equal(0, _state.GetGuardEnforcements(StartupGuard.KeyOf(pin)));
    }

    [Fact]
    public void A_renamed_value_is_matched_by_full_path_even_next_to_another_program_with_the_same_file_name()
    {
        var pin = Pin("Discord", exe: @"C:\Apps\Discord\Update.exe");

        var count = Guard(
            Entry("Slack", enabled: true, exe: @"C:\Apps\Slack\Update.exe"),
            Entry("Discord Updater", enabled: true)).Enforce([pin]);

        Assert.Equal(1, count);
        Assert.Null(Approval(ApprovedRun, "Slack"));
        Assert.False(StartupApprovedCodec.IsEnabled(Approval(ApprovedRun, "Discord Updater")!));
    }

    [Fact]
    public void A_path_shared_by_two_other_entries_is_ambiguous_and_matches_none()
    {
        var pin = Pin("Discord", exe: @"C:\Apps\Discord\Update.exe");

        var count = Guard(Entry("One", enabled: true), Entry("Two", enabled: true)).Enforce([pin]);

        Assert.Equal(0, count);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\wscript.exe")]
    [InlineData(@"C:\Program Files\Java\bin\javaw.exe")]
    [InlineData(@"C:\Windows\System32\rundll32.exe")]
    public void A_shell_or_script_host_is_never_recorded_as_the_program_of_a_pin_and_never_matches(string host)
    {
        var settings = new StartupManagerSettings();
        Assert.True(StartupGuard.TryPin(settings, Entry("Thing", enabled: true, exe: host), DateTimeOffset.UnixEpoch));
        Assert.Null(settings.Pins[0].ExecutablePath);

        var hostPin = Pin("Thing", exe: host);
        Assert.Equal(0, Guard(Entry("Other", enabled: true, exe: host)).Enforce([hostPin]));
    }

    [Fact]
    public void A_renamed_value_is_not_matched_in_another_location()
    {
        var pin = Pin("Discord", StartupLocation.RunUser, exe: @"C:\Apps\Discord\Update.exe");

        var count = Guard(Entry("Discord Updater", enabled: true, StartupLocation.StartupFolderUser)).Enforce([pin]);

        Assert.Equal(0, count);
        Assert.Null(Approval(ApprovedFolder, "Discord Updater"));
    }

    [Fact]
    public void A_startup_folder_entry_is_switched_off_in_its_own_approval_key()
    {
        var pin = Pin("Discord.lnk", StartupLocation.StartupFolderUser);

        var count = Guard(Entry("Discord.lnk", enabled: true, StartupLocation.StartupFolderUser)).Enforce([pin]);

        Assert.Equal(1, count);
        Assert.False(StartupApprovedCodec.IsEnabled(Approval(ApprovedFolder, "Discord.lnk")!));
    }

    [Theory]
    [InlineData(StartupLocation.RunMachine)]
    [InlineData(StartupLocation.RunMachine32)]
    [InlineData(StartupLocation.StartupFolderCommon)]
    [InlineData(StartupLocation.RunOnceUser)]
    [InlineData(StartupLocation.StoreApp)]
    public void A_pin_on_a_machine_or_other_location_is_never_enforced(StartupLocation location)
    {
        var scope = location is StartupLocation.RunOnceUser or StartupLocation.StoreApp ? StartupScope.User : StartupScope.Machine;
        var pin = Pin("Discord", location);
        var guard = Guard(Entry("Discord", enabled: true, location, scope));

        Assert.Equal(0, guard.Enforce([pin]));
        Assert.Null(Approval(ApprovedRun, "Discord"));
        Assert.Equal(0, _state.GetGuardEnforcements(StartupGuard.KeyOf(pin)));
    }

    [Fact]
    public void A_failed_write_is_not_counted()
    {
        var pin = Pin("Discord");
        var guard = new StartupGuard(_logging, _state, _ => [Entry("Discord", enabled: true)],
            (_, _) => StartupChangeOutcome.Failed);

        Assert.Equal(0, guard.Enforce([pin]));
        Assert.Equal(0, _state.GetGuardEnforcements(StartupGuard.KeyOf(pin)));
    }

    [Fact]
    public void A_throwing_reader_ends_the_pass_quietly()
    {
        var guard = new StartupGuard(_logging, _state, _ => throw new IOException("boom"), (_, _) => StartupChangeOutcome.Done);

        Assert.Equal(0, guard.Enforce([Pin("Discord")]));
    }

    [Fact]
    public void Two_enforcements_count_twice()
    {
        var pin = Pin("Discord");
        var guard = Guard(Entry("Discord", enabled: true));

        guard.Enforce([pin]);
        guard.Enforce([pin]);

        Assert.Equal(2, _state.GetGuardEnforcements(StartupGuard.KeyOf(pin)));
    }

    [Theory]
    [InlineData(StartupLocation.RunMachine, StartupScope.Machine)]
    [InlineData(StartupLocation.RunMachine32, StartupScope.Machine)]
    [InlineData(StartupLocation.StartupFolderCommon, StartupScope.Machine)]
    [InlineData(StartupLocation.RunOnceUser, StartupScope.User)]
    [InlineData(StartupLocation.StoreApp, StartupScope.User)]
    public void TryPin_refuses_a_machine_or_other_location(StartupLocation location, StartupScope scope)
    {
        var settings = new StartupManagerSettings();

        Assert.False(StartupGuard.TryPin(settings, Entry("Discord", enabled: true, location, scope), DateTimeOffset.UnixEpoch));
        Assert.Empty(settings.Pins);
    }

    [Fact]
    public void TryPin_refuses_a_service_and_a_task()
    {
        var settings = new StartupManagerSettings();

        foreach (var kind in new[] { StartupKind.Service, StartupKind.Task })
        {
            var entry = Entry("Thing", enabled: true) with { Kind = kind };
            Assert.False(StartupGuard.TryPin(settings, entry, DateTimeOffset.UnixEpoch));
        }

        Assert.Empty(settings.Pins);
    }

    [Fact]
    public void TryPin_adds_the_pin_with_the_program_name_once()
    {
        var settings = new StartupManagerSettings();
        var entry = Entry("Discord", enabled: true);

        Assert.True(StartupGuard.TryPin(settings, entry, DateTimeOffset.UnixEpoch));
        Assert.False(StartupGuard.TryPin(settings, entry with { Name = "DISCORD" }, DateTimeOffset.UnixEpoch));

        var pin = Assert.Single(settings.Pins);
        Assert.Equal("RunUser", pin.Location);
        Assert.Equal("Discord", pin.Name);
        Assert.Equal(@"C:\Apps\Discord\Update.exe", pin.ExecutablePath);
        Assert.Equal(DateTimeOffset.UnixEpoch, pin.PinnedAt);
    }

    [Fact]
    public void TryPin_stops_at_the_cap()
    {
        var settings = new StartupManagerSettings();
        for (var i = 0; i < StartupGuard.MaxPins; i++)
            Assert.True(StartupGuard.TryPin(settings, Entry("App" + i, enabled: true), DateTimeOffset.UnixEpoch));

        Assert.False(StartupGuard.TryPin(settings, Entry("One more", enabled: true), DateTimeOffset.UnixEpoch));
        Assert.Equal(StartupGuard.MaxPins, settings.Pins.Count);
    }
}

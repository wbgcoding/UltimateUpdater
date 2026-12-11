using Microsoft.Win32;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

public class StartupRiskClassifierTests
{
    private const string Windows = @"C:\Windows";

    [Fact]
    public void A_critical_service_is_locked_even_if_its_image_is_missing()
    {
        var entry = Rate(Service("rPcSs") with { TargetMissing = true });

        Assert.Equal(CleanupRiskLevel.Risky, entry.Risk);
        Assert.Equal(StartupRiskReason.SystemCritical, entry.RiskReason);
        Assert.True(entry.IsSystem);
        Assert.True(entry.Locked);
    }

    [Theory]
    [InlineData(@"c:/windows/System32/example.dll", "Example")]
    [InlineData(@"C:\Tools\example.exe", "microsoft corporation")]
    public void A_windows_image_or_microsoft_service_publisher_marks_a_noncritical_service_as_system(string path, string publisher)
    {
        var entry = Rate(Service("Example") with { ExecutablePath = path, Publisher = publisher });

        AssertConsidered(entry, StartupRiskReason.Microsoft);
        Assert.True(entry.IsSystem);
        Assert.False(entry.Locked);
    }

    [Theory]
    [InlineData(@"C:\WindowsApps\example.exe")]
    [InlineData(@"C:\Windows\..\Example\example.exe")]
    [InlineData(@"\\host\C$\Windows\example.exe")]
    public void A_service_path_outside_the_windows_folder_does_not_make_it_system(string path)
    {
        var entry = Rate(Service("Example") with { ExecutablePath = path });

        Assert.Equal(CleanupRiskLevel.Safe, entry.Risk);
        Assert.Equal(StartupRiskReason.None, entry.RiskReason);
        Assert.False(entry.IsSystem);
    }

    [Fact]
    public void A_task_in_the_microsoft_tree_remains_system_even_if_its_target_is_missing()
    {
        var entry = Rate(Task(@"\microsoft\Windows\Example") with { TargetMissing = true });

        AssertConsidered(entry, StartupRiskReason.Microsoft);
        Assert.True(entry.IsSystem);
        Assert.False(entry.Locked);
    }

    [Fact]
    public void A_task_in_a_similarly_named_folder_is_not_system()
    {
        var entry = Rate(Task(@"\MicrosoftTools\Example"));

        Assert.Equal(CleanupRiskLevel.Safe, entry.Risk);
        Assert.False(entry.IsSystem);
    }

    [Theory]
    [InlineData("Realtek Semiconductor", null)]
    [InlineData(null, @"C:\Program Files\NVIDIA Corporation\tray.exe")]
    public void A_driver_helper_matches_by_publisher_or_path(string? publisher, string? path)
    {
        var entry = Rate(App("Tray") with { Publisher = publisher, ExecutablePath = path, Scope = StartupScope.Machine });

        AssertConsidered(entry, StartupRiskReason.DriverHelper);
        Assert.False(entry.IsSystem);
        Assert.False(entry.Locked);
    }

    [Theory]
    [InlineData("ESET, spol. s r.o.")]
    [InlineData("AVG Technologies")]
    [InlineData("NortonLifeLock Inc.")]
    [InlineData("F-Secure Corporation")]
    [InlineData("G DATA CyberDefense AG")]
    public void Security_vendors_are_risky_without_locking_the_entry(string publisher)
    {
        var entry = Rate(Service("Protection") with
        {
            Publisher = publisher,
            ExecutablePath = @"C:\Windows\System32\protection.dll",
        });

        Assert.Equal(CleanupRiskLevel.Risky, entry.Risk);
        Assert.Equal(StartupRiskReason.Security, entry.RiskReason);
        Assert.True(entry.IsSystem);
        Assert.False(entry.Locked);
    }

    [Theory]
    [InlineData("Preset Software")]
    [InlineData("NavGear Inc.")]
    [InlineData("AVGadget Inc.")]
    public void Publisher_name_fragments_do_not_match_security_vendors(string publisher)
    {
        var entry = Rate(App("Example") with { Publisher = publisher });

        Assert.Equal(StartupRiskReason.None, entry.RiskReason);
    }

    [Fact]
    public void Windows_security_is_risky_even_with_a_microsoft_publisher()
    {
        var entry = Rate(App("SecurityHealth") with
        {
            Publisher = "Microsoft Corporation",
            ExecutablePath = @"C:\Windows\System32\SecurityHealthSystray.exe",
        });

        Assert.Equal(CleanupRiskLevel.Risky, entry.Risk);
        Assert.Equal(StartupRiskReason.Security, entry.RiskReason);
        Assert.False(entry.Locked);
    }

    [Fact]
    public void An_ordinary_machine_app_is_considered()
    {
        var entry = Rate(App("Example") with { Scope = StartupScope.Machine });

        AssertConsidered(entry, StartupRiskReason.MachineScope);
    }

    [Fact]
    public void Discord_in_user_run_has_no_risk_dot()
    {
        var entry = Rate(App("Discord") with { ExecutablePath = @"C:\Apps\Discord\Discord.exe" });

        Assert.Equal(CleanupRiskLevel.Safe, entry.Risk);
        Assert.Equal(StartupRiskReason.None, entry.RiskReason);
        Assert.Null(StartupRiskClassifier.ReasonKey(entry.RiskReason));
    }

    [Fact]
    public void A_missing_target_on_an_ordinary_app_is_safe_to_remove()
    {
        var entry = Rate(App("Missing") with { Scope = StartupScope.Machine, TargetMissing = true });

        Assert.Equal(CleanupRiskLevel.Safe, entry.Risk);
        Assert.Equal(StartupRiskReason.BrokenTarget, entry.RiskReason);
        Assert.False(entry.IsSystem);
        Assert.False(entry.Locked);
    }

    [Fact]
    public void Existing_task_and_store_policy_locks_are_preserved()
    {
        var ownTask = Rate(Task(@"\UltimateUpdater Example") with { IsOwn = true });
        var storeApp = Rate(App("Store") with { Location = StartupLocation.StoreApp, Locked = true, TargetMissing = true });

        Assert.True(ownTask.Locked);
        Assert.True(storeApp.Locked);
        Assert.NotEqual(StartupRiskReason.BrokenTarget, storeApp.RiskReason);
    }

    [Fact]
    public void Every_reason_with_a_tooltip_resolves_to_a_resource()
    {
        foreach (var reason in Enum.GetValues<StartupRiskReason>().Where(reason => reason != StartupRiskReason.None))
        {
            var key = StartupRiskClassifier.ReasonKey(reason);
            Assert.NotNull(key);
            Assert.NotEqual(key, LocalizationService.Instance[key!]);
        }
    }

    private static StartupEntry Rate(StartupEntry entry) => StartupRiskClassifier.Classify(entry, Windows);

    private static void AssertConsidered(StartupEntry entry, StartupRiskReason reason)
    {
        Assert.Equal(CleanupRiskLevel.Considered, entry.Risk);
        Assert.Equal(reason, entry.RiskReason);
    }

    private static StartupEntry App(string name) => new()
    {
        Kind = StartupKind.App, Location = StartupLocation.RunUser, Scope = StartupScope.User,
        Name = name, DisplayName = name,
    };

    private static StartupEntry Service(string name) => new()
    {
        Kind = StartupKind.Service, Location = StartupLocation.Service, Scope = StartupScope.Machine,
        ServiceName = name, Name = name, DisplayName = name,
    };

    private static StartupEntry Task(string path) => new()
    {
        Kind = StartupKind.Task, Location = StartupLocation.Task, Scope = StartupScope.Machine,
        TaskPath = path, Name = path, DisplayName = path,
    };
}

public class CriticalServicesTests
{
    [Theory]
    [InlineData("wscsvc")]
    [InlineData("Sense")]
    [InlineData("SgrmBroker")]
    [InlineData("MDCoreSvc")]
    [InlineData("windefend")]
    [InlineData("NgcSvc")]
    [InlineData("NgcCtnrSvc")]
    [InlineData("WbioSrvc")]
    [InlineData("AppIDSvc")]
    [InlineData("netlogon")]
    [InlineData("VSS")]
    [InlineData("swprv")]
    [InlineData("TextInputManagementService")]
    [InlineData("PolicyAgent")]
    public void The_security_services_are_protected_whatever_the_spelling(string name)
    {
        Assert.Contains(name, CriticalServices.Names);
    }
}

[Trait("Layer", "Integration")]
public class CriticalServicesWindowsTests
{
    [Fact]
    public void Every_critical_service_is_registered_on_clean_Windows_11()
    {
        if (Environment.GetEnvironmentVariable("UU_VERIFY_CLEAN_WINDOWS_SERVICES") != "1")
            return;

        Assert.True(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000));
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var services = machine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services", writable: false);
        Assert.NotNull(services);
        var missing = CriticalServices.Names.Except(CriticalServices.OptionalNames).Except(services!.GetSubKeyNames(), StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);

        Assert.Empty(missing);
    }
}

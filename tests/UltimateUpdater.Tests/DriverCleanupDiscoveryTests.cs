using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The pure judgment behind the driver cleanup category, driven entirely from fabricated device/package
/// lists: no real hardware, no SetupAPI call and no elevation required.
/// </summary>
public class DriverCleanupDiscoveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 26, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Runs the device judgment at a clock far enough ahead that every fabricated last-seen date
    /// counts as long unused; the one-year rule has its own tests below with an explicit clock.</summary>
    private static IReadOnlyList<DriverDeviceCandidate> Discover(
        IReadOnlyList<DriverDeviceInfo> devices, IReadOnlyList<DriverPackageInfo> packages) =>
        DriverCleanupDiscovery.DiscoverDisconnectedDevices(devices, packages, Now.AddYears(10));

    private static DriverDeviceInfo Device(
        string instanceId, string friendlyName, string className, bool present, string? infPath,
        DateTimeOffset? lastArrival = null, DateTimeOffset? lastRemoval = null, string? driverVersion = null,
        DateTimeOffset? driverDate = null, DateTimeOffset? installDate = null,
        DateTimeOffset? firstInstallDate = null, DateTimeOffset? registryWriteDate = null) =>
        new(instanceId, friendlyName, className, present, infPath, driverVersion, driverDate, lastArrival, lastRemoval,
            installDate, firstInstallDate, registryWriteDate);

    private static DriverPackageInfo Package(
        string packageName, string provider, string className, string? version, DateTimeOffset? date,
        string originalName, long sizeBytes = 1024, string? storePath = null) =>
        new(packageName, provider, className, version, date, originalName, sizeBytes, storePath);

    [Fact]
    public void A_non_present_device_on_a_third_party_package_is_offered()
    {
        var devices = new[]
        {
            Device("USB\\VID_1234", "Old Scanner", "Image", present: false, @"C:\Windows\INF\oem12.inf",
                lastRemoval: Now.AddDays(-30)),
        };

        var found = Discover(devices, []);

        Assert.Single(found);
        Assert.Equal("oem12.inf", found[0].PackageName);
    }

    [Fact]
    public void A_present_device_is_never_offered_even_on_a_third_party_package()
    {
        var devices = new[]
        {
            Device("USB\\VID_1234", "Connected Scanner", "Image", present: true, @"C:\Windows\INF\oem12.inf"),
        };

        Assert.Empty(Discover(devices, []));
    }

    [Fact]
    public void A_device_on_an_inbox_driver_is_never_offered()
    {
        // An inbox driver's own .inf never carries the oemN.inf shape pnputil gives a third-party package.
        var devices = new[]
        {
            Device("USB\\VID_5678", "Generic USB Hub", "USB", present: false, @"C:\Windows\INF\usb.inf",
                lastRemoval: Now.AddDays(-500)),
        };

        Assert.Empty(Discover(devices, []));
    }

    [Theory]
    [InlineData("System")]
    [InlineData("Computer")]
    [InlineData("Processor")]
    [InlineData("Volume")]
    [InlineData("SoftwareDevice")]
    public void A_device_of_an_excluded_class_is_never_offered_even_when_non_present(string excludedClass)
    {
        var devices = new[]
        {
            Device("ACPI\\SOMETHING", "System component", excludedClass, present: false, @"C:\Windows\INF\oem3.inf",
                lastRemoval: Now.AddDays(-500)),
        };

        Assert.Empty(Discover(devices, []));
    }

    [Fact]
    public void A_device_with_no_package_at_all_is_never_offered()
    {
        var devices = new[]
        {
            Device("ROOT\\PHANTOM", "Ghost device", "Unknown", present: false, infPath: null),
        };

        Assert.Empty(Discover(devices, []));
    }

    [Fact]
    public void Rows_sort_oldest_last_use_first_and_an_undated_device_is_left_out()
    {
        var devices = new[]
        {
            Device("A", "Newer", "Image", false, @"C:\Windows\INF\oem1.inf", lastRemoval: Now.AddDays(-10)),
            Device("B", "Oldest", "Image", false, @"C:\Windows\INF\oem2.inf", lastRemoval: Now.AddDays(-900)),
            Device("C", "Unknown date", "Image", false, @"C:\Windows\INF\oem3.inf"),
            Device("D", "Uses arrival only", "Image", false, @"C:\Windows\INF\oem4.inf", lastArrival: Now.AddDays(-500)),
        };

        var found = Discover(devices, []);

        Assert.Equal(["B", "D", "A"], found.Select(d => d.InstanceId));
    }

    [Fact]
    public void Last_removal_date_wins_over_last_arrival_date_when_both_are_present()
    {
        var devices = new[]
        {
            Device("A", "Device", "Image", false, @"C:\Windows\INF\oem1.inf",
                lastArrival: Now.AddDays(-5), lastRemoval: Now.AddDays(-800)),
        };

        var found = Discover(devices, []);

        Assert.Equal(Now.AddDays(-800), found[0].LastConnected);
    }

    /// <summary>Last-seen fallback chain: removal, then arrival, then install date, then first-install
    /// date, then the registry key's own last-write time, in that order, each only consulted when every
    /// earlier one is missing. The kind carried alongside says which family produced it, so the row's own
    /// text never claims "last connected" for what is really an install date.</summary>
    [Theory]
    [InlineData(true, true, true, true, DriverLastSeenKind.Connected)]
    [InlineData(false, true, true, true, DriverLastSeenKind.Connected)]
    [InlineData(false, false, true, true, DriverLastSeenKind.Installed)]
    [InlineData(false, false, false, true, DriverLastSeenKind.Installed)]
    [InlineData(false, false, false, false, DriverLastSeenKind.Installed)]
    public void The_last_seen_fallback_chain_tries_every_source_in_order(
        bool hasRemoval, bool hasArrival, bool hasInstall, bool hasFirstInstall, DriverLastSeenKind expectedKind)
    {
        // Every source that is "present" for this case carries a DIFFERENT date, so picking the wrong one
        // is distinguishable, not just picking the right kind by accident.
        var devices = new[]
        {
            Device("A", "Device", "Sound", present: false, @"C:\Windows\INF\oem1.inf",
                lastArrival: hasArrival ? Now.AddDays(-1) : null,
                lastRemoval: hasRemoval ? Now.AddDays(-2) : null,
                installDate: hasInstall ? Now.AddDays(-3) : null,
                firstInstallDate: hasFirstInstall ? Now.AddDays(-4) : null,
                registryWriteDate: Now.AddDays(-5)),
        };

        var found = Discover(devices, []);

        Assert.Equal(expectedKind, found[0].LastConnectedKind);
        var expectedDate = hasRemoval ? Now.AddDays(-2)
            : hasArrival ? Now.AddDays(-1)
            : hasInstall ? Now.AddDays(-3)
            : hasFirstInstall ? Now.AddDays(-4)
            : Now.AddDays(-5);
        Assert.Equal(expectedDate, found[0].LastConnected);
    }

    /// <summary>A disconnected device row's tooltip facts come from its own bound package,
    /// joined by package name, purely for display.</summary>
    [Fact]
    public void A_disconnected_devices_row_carries_its_bound_packages_facts_for_the_tooltip()
    {
        var devices = new[]
        {
            Device("A", "Old Scanner", "Image", present: false, @"C:\Windows\INF\oem12.inf", lastRemoval: Now.AddDays(-30)),
        };
        var packages = new[]
        {
            Package("oem12.inf", "Acme", "Image", "1.2.3.4", Now.AddYears(-1), "acmescan.inf", sizeBytes: 4096,
                storePath: @"C:\Windows\System32\DriverStore\FileRepository\acmescan.inf_amd64_abc123"),
        };

        var found = Discover(devices, packages);

        Assert.Equal("Acme", found[0].Provider);
        Assert.Equal("acmescan.inf", found[0].OriginalName);
        Assert.Equal(@"C:\Windows\System32\DriverStore\FileRepository\acmescan.inf_amd64_abc123", found[0].StorePath);
        Assert.Equal("1.2.3.4", found[0].Version);
        Assert.Equal(Now.AddYears(-1), found[0].Date);
        Assert.Equal(4096, found[0].SizeBytes);
    }

    [Fact]
    public void A_disconnected_devices_row_still_appears_when_its_bound_package_no_longer_resolves()
    {
        var devices = new[]
        {
            Device("A", "Old Scanner", "Image", present: false, @"C:\Windows\INF\oem12.inf", lastRemoval: Now.AddDays(-30)),
        };

        var found = Discover(devices, []);

        Assert.Single(found);
        Assert.Null(found[0].Provider);
        Assert.Equal(0, found[0].SizeBytes);
    }

    /// <summary>The "installed now" tooltip fact carries the confidently newer package's own
    /// version/date, both for a standalone superseded package row and for a disconnected device row whose
    /// bound package happens to be the superseded one - never guessed when nothing is confidently newer.</summary>
    [Fact]
    public void A_superseded_packages_row_carries_the_newer_packages_version_and_date()
    {
        var devices = new[]
        {
            Device("A", "Device", "Sound", present: false, @"C:\Windows\INF\oem7.inf"),
            Device("B", "Device", "Sound", present: true, @"C:\Windows\INF\oem9.inf"),
        };
        var packages = new[]
        {
            Package("oem7.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
            Package("oem9.inf", "Acme", "Sound", "2.0.0.0", Now.AddMonths(-1), "acmesnd.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages(devices, packages);

        var superseded = Assert.Single(found);
        Assert.Equal("oem7.inf", superseded.PackageName);
        Assert.Equal("2.0.0.0", superseded.NewerVersion);
        Assert.Equal(Now.AddMonths(-1), superseded.NewerDate);
    }

    /// <summary>A rolled-back or maker-pinned driver: the older package is the one a connected device runs on.</summary>
    [Fact]
    public void A_superseded_package_a_present_device_is_bound_to_is_never_offered()
    {
        var devices = new[]
        {
            Device("A", "Pinned device", "Sound", present: true, @"C:\Windows\INF\oem7.inf"),
            Device("B", "Other device", "Sound", present: false, @"C:\Windows\INF\oem9.inf"),
        };
        var packages = new[]
        {
            Package("oem7.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
            Package("oem9.inf", "Acme", "Sound", "2.0.0.0", Now.AddMonths(-1), "acmesnd.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages(devices, packages);

        Assert.DoesNotContain(found, c => c.PackageName == "oem7.inf");
    }

    [Fact]
    public void An_unbound_packages_row_never_carries_a_newer_version_when_nothing_supersedes_it()
    {
        var packages = new[] { Package("oem7.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf") };

        var found = DriverCleanupDiscovery.DiscoverOldPackages([], packages);

        var only = Assert.Single(found);
        Assert.Null(only.NewerVersion);
        Assert.Null(only.NewerDate);
    }

    /// <summary>An Extension INF is layered on a device's base driver and never is that device's own
    /// DriverInfPath, so "nothing points at it" proves nothing: it must not be offered for removal.</summary>
    [Theory]
    [InlineData("Extension")]
    [InlineData("extension")]
    [InlineData("SoftwareComponent")]
    public void An_additive_class_package_is_never_offered_even_with_no_device_bound(string className)
    {
        var packages = new[]
        {
            Package("oem20.inf", "Acme", className, "1.0.0.0", Now.AddYears(-2), "acmeext.inf"),
            Package("oem21.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages([], packages);

        var only = Assert.Single(found);
        Assert.Equal("oem21.inf", only.PackageName);
    }

    [Theory]
    [InlineData("NetService")]
    [InlineData("NetTrans")]
    [InlineData("NetClient")]
    [InlineData("LegacyDriver")]
    [InlineData("Printer")]
    [InlineData("netservice")]
    public void A_service_loaded_class_package_is_never_offered_even_with_no_device_bound(string className)
    {
        var packages = new[]
        {
            Package("oem30.inf", "Acme", className, "1.0.0.0", Now.AddYears(-2), "acmenet.inf"),
            Package("oem31.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages([], packages);

        Assert.Equal("oem31.inf", Assert.Single(found).PackageName);
    }

    [Fact]
    public void A_primitive_inf_without_a_manufacturer_section_is_never_offered()
    {
        var packages = new[]
        {
            new DriverPackageInfo("oem40.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmeprim.inf", 1024,
                null, HasManufacturerSection: false),
            Package("oem41.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages([], packages);

        Assert.Equal("oem41.inf", Assert.Single(found).PackageName);
    }

    [Fact]
    public void A_normal_superseded_package_is_still_offered_next_to_the_excluded_ones()
    {
        var devices = new[] { Device("A", "Device", "Sound", present: true, @"C:\Windows\INF\oem51.inf") };
        var packages = new[]
        {
            Package("oem50.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
            Package("oem51.inf", "Acme", "Sound", "2.0.0.0", Now.AddMonths(-1), "acmesnd.inf"),
            Package("oem52.inf", "Acme", "NetService", "1.0.0.0", Now.AddYears(-2), "acmesvc.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages(devices, packages);

        Assert.Equal("oem50.inf", Assert.Single(found).PackageName);
    }

    [Fact]
    public void A_disconnected_device_whose_bound_package_is_a_primitive_inf_is_not_offered()
    {
        var devices = new[]
        {
            Device("A", "Odd", "Sound", present: false, @"C:\Windows\INF\oem60.inf", lastRemoval: Now.AddDays(-400)),
        };
        var packages = new[]
        {
            new DriverPackageInfo("oem60.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmeprim.inf", 1024,
                null, HasManufacturerSection: false),
        };

        Assert.Empty(Discover(devices, packages));
    }

    [Fact]
    public void A_superseded_additive_class_package_is_never_offered_either()
    {
        var devices = new[] { Device("A", "Device", "Sound", present: true, @"C:\Windows\INF\oem9.inf") };
        var packages = new[]
        {
            Package("oem7.inf", "Acme", "Extension", "1.0.0.0", Now.AddYears(-2), "acmeext.inf"),
            Package("oem9.inf", "Acme", "Extension", "2.0.0.0", Now.AddMonths(-1), "acmeext.inf"),
        };

        Assert.Empty(DriverCleanupDiscovery.DiscoverOldPackages(devices, packages));
    }

    [Fact]
    public void A_disconnected_devices_row_carries_the_newer_version_when_its_bound_package_is_superseded()
    {
        var devices = new[]
        {
            // Disconnected, still bound to the OLDER package of the group - the newer package (oem9.inf) is
            // bound to a different, present device, so the older one is genuinely offered as "disconnected".
            Device("A", "Old Device", "Sound", present: false, @"C:\Windows\INF\oem7.inf", lastRemoval: Now.AddDays(-30)),
            Device("B", "Device", "Sound", present: true, @"C:\Windows\INF\oem9.inf"),
        };
        var packages = new[]
        {
            Package("oem7.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
            Package("oem9.inf", "Acme", "Sound", "2.0.0.0", Now.AddMonths(-1), "acmesnd.inf"),
        };

        var found = Discover(devices, packages);

        Assert.Equal("2.0.0.0", found[0].NewerVersion);
        Assert.Equal(Now.AddMonths(-1), found[0].NewerDate);
    }

    [Fact]
    public void A_package_bound_to_no_device_at_all_is_an_old_package()
    {
        var devices = Array.Empty<DriverDeviceInfo>();
        var packages = new[] { Package("oem7.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf") };

        var found = DriverCleanupDiscovery.DiscoverOldPackages(devices, packages);

        Assert.Single(found);
        Assert.Equal("oem7.inf", found[0].PackageName);
    }

    [Fact]
    public void A_package_bound_to_a_present_device_and_not_superseded_is_never_offered()
    {
        var devices = new[] { Device("A", "Device", "Sound", present: true, @"C:\Windows\INF\oem7.inf") };
        var packages = new[] { Package("oem7.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf") };

        Assert.Empty(DriverCleanupDiscovery.DiscoverOldPackages(devices, packages));
    }

    [Fact]
    public void An_older_version_of_a_package_still_bound_to_a_disconnected_device_is_offered_when_a_newer_one_exists()
    {
        // Both packages are bound to a device (never "unused" on their own); only the supersede-by-version
        // rule decides here, and the older one's device is not connected.
        var devices = new[]
        {
            Device("A", "Device", "Sound", present: false, @"C:\Windows\INF\oem7.inf"),
            Device("B", "Device", "Sound", present: true, @"C:\Windows\INF\oem9.inf"),
        };
        var packages = new[]
        {
            Package("oem7.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
            Package("oem9.inf", "Acme", "Sound", "2.0.0.0", Now.AddMonths(-1), "acmesnd.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages(devices, packages);

        Assert.Equal(["oem7.inf"], found.Select(f => f.PackageName));
    }

    [Fact]
    public void The_newest_package_of_a_group_is_never_offered_as_old()
    {
        // Both bound to a present device, so "unused" never applies; only the supersede rule decides.
        var devices = new[]
        {
            Device("A", "Device", "Sound", present: true, @"C:\Windows\INF\oem1.inf"),
            Device("B", "Device", "Sound", present: true, @"C:\Windows\INF\oem2.inf"),
        };
        var packages = new[]
        {
            Package("oem1.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
            Package("oem2.inf", "Acme", "Sound", "2.0.0.0", Now.AddMonths(-1), "acmesnd.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages(devices, packages);

        Assert.DoesNotContain(found, f => f.PackageName == "oem2.inf");
    }

    [Fact]
    public void Two_packages_from_different_providers_with_the_same_original_name_are_never_compared()
    {
        var packages = new[]
        {
            Package("oem1.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "driver.inf"),
            Package("oem2.inf", "OtherCo", "Sound", "2.0.0.0", Now.AddMonths(-1), "driver.inf"),
        };

        // Each is bound to no device, so both are offered as "unused"; neither is additionally flagged
        // "superseded" by the other provider's package.
        var found = DriverCleanupDiscovery.DiscoverOldPackages([], packages);

        Assert.Equal(2, found.Count);
    }

    [Fact]
    public void Packages_with_no_orderable_date_or_version_are_never_guessed_as_older_or_newer()
    {
        var devices = new[]
        {
            Device("A", "Device", "Sound", present: true, @"C:\Windows\INF\oem1.inf"),
            Device("B", "Device", "Sound", present: true, @"C:\Windows\INF\oem2.inf"),
        };
        var packages = new[]
        {
            Package("oem1.inf", "Acme", "Sound", null, null, "acmesnd.inf"),
            Package("oem2.inf", "Acme", "Sound", null, null, "acmesnd.inf"),
        };

        // Both are bound to a present device and neither can be confidently ordered against the other:
        // neither is offered.
        Assert.Empty(DriverCleanupDiscovery.DiscoverOldPackages(devices, packages));
    }

    [Theory]
    [InlineData("oem1.inf", true)]
    [InlineData("OEM42.INF", true)]
    [InlineData("oem.inf", false)]
    [InlineData("usb.inf", false)]
    [InlineData("oem1.pnf", false)]
    [InlineData("../oem1.inf", false)]
    [InlineData(null, false)]
    public void IsOemPackageName_only_accepts_the_pnputil_shape(string? name, bool expected) =>
        Assert.Equal(expected, DriverCleanupDiscovery.IsOemPackageName(name));

    private static DriverDeviceInfo OldDeviceSeen(DateTimeOffset? removal = null, DateTimeOffset? install = null) =>
        Device("A", "Old Scanner", "Image", present: false, @"C:\Windows\INF\oem12.inf",
            lastRemoval: removal, installDate: install);

    [Theory]
    [InlineData(366, true)]
    [InlineData(365, false)]
    [InlineData(364, false)]
    [InlineData(10, false)]
    public void A_disconnected_device_is_offered_only_after_a_year(int daysAgo, bool offered)
    {
        var found = DriverCleanupDiscovery.DiscoverDisconnectedDevices(
            [OldDeviceSeen(removal: Now.AddDays(-daysAgo))], [], Now);

        Assert.Equal(offered, found.Count == 1);
    }

    [Fact]
    public void A_recent_install_date_hides_a_device_with_no_connection_event()
    {
        Assert.Empty(DriverCleanupDiscovery.DiscoverDisconnectedDevices(
            [OldDeviceSeen(install: Now.AddDays(-20))], [], Now));
        Assert.Single(DriverCleanupDiscovery.DiscoverDisconnectedDevices(
            [OldDeviceSeen(install: Now.AddDays(-800))], [], Now));
    }

    [Fact]
    public void A_date_in_the_future_hides_the_device()
    {
        Assert.Empty(DriverCleanupDiscovery.DiscoverDisconnectedDevices(
            [OldDeviceSeen(removal: Now.AddDays(30))], [], Now));
    }

    [Fact]
    public void A_device_with_no_date_at_all_is_not_offered_and_the_count_is_logged()
    {
        var lines = new List<string>();

        var found = DriverCleanupDiscovery.DiscoverDisconnectedDevices([OldDeviceSeen()], [], Now, lines.Add);

        Assert.Empty(found);
        var line = Assert.Single(lines);
        Assert.Contains("1 disconnected device", line);
    }

    [Fact]
    public void A_device_past_a_year_is_offered_while_a_dateless_one_beside_it_is_not()
    {
        var devices = new[]
        {
            OldDeviceSeen(removal: Now.AddDays(-366)),
            Device("B", "Dateless", "Image", present: false, @"C:\Windows\INF\oem13.inf"),
        };
        var lines = new List<string>();

        var found = DriverCleanupDiscovery.DiscoverDisconnectedDevices(devices, [], Now, lines.Add);

        Assert.Equal("A", Assert.Single(found).InstanceId);
        Assert.Single(lines);
    }

    [Fact]
    public void Only_a_superseded_package_is_marked_for_preselection()
    {
        var packages = new[]
        {
            Package("oem7.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
            Package("oem9.inf", "Acme", "Sound", "2.0.0.0", Now.AddMonths(-1), "acmesnd.inf"),
            Package("oem11.inf", "Other", "Image", "1.0.0.0", Now.AddYears(-3), "unused.inf"),
        };
        var devices = new[]
        {
            Device("P", "Sound card", "Sound", present: true, @"C:\Windows\INF\oem9.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages(devices, packages).ToDictionary(c => c.PackageName);

        Assert.True(found["oem7.inf"].IsSuperseded);
        Assert.Equal("2.0.0.0", found["oem7.inf"].NewerVersion);
        Assert.False(found["oem11.inf"].IsSuperseded);
        Assert.False(found.ContainsKey("oem9.inf"));
    }

    [Fact]
    public void A_package_without_a_parseable_date_never_makes_every_copy_superseded()
    {
        var packages = new[]
        {
            Package("oem1.inf", "Acme", "Sound", "3.0.0.0", new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), "acmesnd.inf"),
            Package("oem2.inf", "Acme", "Sound", "2.0.0.0", null, "acmesnd.inf"),
            Package("oem3.inf", "Acme", "Sound", "1.0.0.0", new DateTimeOffset(2021, 1, 1, 0, 0, 0, TimeSpan.Zero), "acmesnd.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages([], packages).ToDictionary(c => c.PackageName);

        Assert.True(found["oem1.inf"].IsSuperseded);
        Assert.False(found["oem2.inf"].IsSuperseded);
        Assert.False(found["oem3.inf"].IsSuperseded);
    }

    [Fact]
    public void A_dated_and_an_undated_copy_are_never_judged_against_each_other()
    {
        var packages = new[]
        {
            Package("oem1.inf", "Acme", "Sound", "1.0.0.0", new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), "acmesnd.inf"),
            Package("oem2.inf", "Acme", "Sound", "2.0.0.0", null, "acmesnd.inf"),
        };

        var found = DriverCleanupDiscovery.DiscoverOldPackages([], packages);

        Assert.All(found, c => Assert.False(c.IsSuperseded));
    }

    [Fact]
    public void A_superseded_package_still_bound_to_a_connected_device_is_not_offered_at_all()
    {
        var packages = new[]
        {
            Package("oem7.inf", "Acme", "Sound", "1.0.0.0", Now.AddYears(-2), "acmesnd.inf"),
            Package("oem9.inf", "Acme", "Sound", "2.0.0.0", Now.AddMonths(-1), "acmesnd.inf"),
        };
        var devices = new[]
        {
            Device("P", "Pinned", "Sound", present: true, @"C:\Windows\INF\oem7.inf"),
        };

        Assert.DoesNotContain(DriverCleanupDiscovery.DiscoverOldPackages(devices, packages), c => c.PackageName == "oem7.inf");
    }
}

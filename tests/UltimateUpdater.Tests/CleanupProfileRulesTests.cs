using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// The two built-in cleanup profiles are rules over the catalogue, so a new area is sorted in without a list
/// to edit. Standard is the normal safe preset; Thorough adds the maintenance rows.
/// </summary>
public class CleanupProfileRulesTests
{
    private static CleanupTarget Row(
        string id, CleanupKind kind = CleanupKind.Directories, bool defaultEnabled = true,
        CleanupRiskLevel risk = CleanupRiskLevel.Safe, DriveMediaType media = DriveMediaType.Unknown) =>
        new(id, "x", "y", kind, defaultEnabled, risk, "z") { MediaType = media };

    private static IReadOnlyList<CleanupTarget> Synthetic() =>
    [
        Row("user-temp"),
        Row("windows-temp"),
        Row("disk-cleanup", CleanupKind.DiskCleanup),
        Row("recycle-bin", CleanupKind.RecycleBin, defaultEnabled: false, risk: CleanupRiskLevel.Considered),
        Row("memory-dumps", defaultEnabled: false, risk: CleanupRiskLevel.Considered),
        Row("considered-on", defaultEnabled: true, risk: CleanupRiskLevel.Considered),
        Row("system-repair-dism", CleanupKind.SystemRepair, defaultEnabled: false, risk: CleanupRiskLevel.Considered),
        Row("system-repair-sfc", CleanupKind.SystemRepair, defaultEnabled: false, risk: CleanupRiskLevel.Considered),
        Row("component-cleanup", CleanupKind.SystemRepair, defaultEnabled: true, risk: CleanupRiskLevel.Considered),
        Row("component-resetbase", CleanupKind.SystemRepair, defaultEnabled: false, risk: CleanupRiskLevel.Risky),
        Row("defrag-C", CleanupKind.Defragmentation, false, CleanupRiskLevel.Considered, DriveMediaType.Ssd),
        Row("defrag-D", CleanupKind.Defragmentation, false, CleanupRiskLevel.Considered, DriveMediaType.Hdd),
        Row("defrag-E", CleanupKind.Defragmentation, false, CleanupRiskLevel.Considered, DriveMediaType.Unspecified),
        Row("driver-cleanup", CleanupKind.DriverCleanup, defaultEnabled: false, risk: CleanupRiskLevel.Risky),
    ];

    [Fact]
    public void Standard_contains_only_safe_default_rows_without_repair_defrag_or_component_store()
    {
        var catalog = Synthetic();

        var standard = CleanupProfileRules.Resolve(CleanupProfileIds.Standard, catalog, null);

        Assert.Equal(new[] { "disk-cleanup", "user-temp", "windows-temp" }, standard.Order().ToArray());

        // Even a safe, default-on repair, component or drive row is kept out by kind and id, not by luck of its flags.
        Assert.False(CleanupProfileRules.InStandard(Row("x-repair", CleanupKind.SystemRepair)));
        Assert.False(CleanupProfileRules.InStandard(Row("x-defrag", CleanupKind.Defragmentation)));
        Assert.False(CleanupProfileRules.InStandard(Row("component-extra")));
    }

    [Fact]
    public void Thorough_adds_component_cleanup_dism_sfc_and_only_ssd_drive_rows()
    {
        var thorough = CleanupProfileRules.Resolve(CleanupProfileIds.Thorough, Synthetic(), null);
        var standard = CleanupProfileRules.Resolve(CleanupProfileIds.Standard, Synthetic(), null);

        Assert.Subset(thorough.ToHashSet(), standard.ToHashSet());
        Assert.Equal(
            new[] { "component-cleanup", "defrag-C", "system-repair-dism", "system-repair-sfc" },
            thorough.Except(standard).Order().ToArray());
        Assert.DoesNotContain("defrag-D", thorough);
        Assert.DoesNotContain("defrag-E", thorough);
    }

    [Fact]
    public void Thorough_never_contains_resetbase_or_a_red_row()
    {
        var catalog = Synthetic();

        var thorough = CleanupProfileRules.Resolve(CleanupProfileIds.Thorough, catalog, null);

        Assert.DoesNotContain("component-resetbase", thorough);
        Assert.DoesNotContain("driver-cleanup", thorough);
        Assert.DoesNotContain(catalog.Where(t => t.RiskLevel == CleanupRiskLevel.Risky), t => thorough.Contains(t.Id));
    }

    [Fact]
    public void A_user_profile_ignores_unknown_ids_and_leaves_new_rows_off()
    {
        var catalog = Synthetic();
        var profile = new CleanupProfile
        {
            Id = CleanupProfileIds.NewUserId(),
            Name = "mine",
            Selection = new Dictionary<string, bool>
            {
                ["user-temp"] = true,
                ["windows-temp"] = false,
                ["a-row-from-a-newer-version"] = true,
            },
        };

        var resolved = CleanupProfileRules.Resolve(profile.Id, catalog, profile);

        // "disk-cleanup" is new to this profile and stays off; the unknown id is not invented.
        Assert.Equal(new[] { "user-temp" }, resolved.ToArray());
    }

    [Fact]
    public void A_user_profile_never_ticks_a_row_reserved_for_a_click_on_that_row()
    {
        var catalog = new List<CleanupTarget>(Synthetic())
        {
            Row("restore-points", CleanupKind.RestorePoints, defaultEnabled: false, risk: CleanupRiskLevel.Considered),
            Row("custom-task-1", CleanupKind.CustomTask, defaultEnabled: false, risk: CleanupRiskLevel.Considered),
            Row("hibernation", CleanupKind.HibernationInfo, defaultEnabled: false, risk: CleanupRiskLevel.Considered),
        };
        var profile = new CleanupProfile
        {
            Id = CleanupProfileIds.NewUserId(),
            Name = "mine",
            Selection = catalog.ToDictionary(t => t.Id, _ => true),
        };

        var resolved = CleanupProfileRules.Resolve(profile.Id, catalog, profile);

        Assert.DoesNotContain("restore-points", resolved);
        Assert.DoesNotContain("custom-task-1", resolved);
        Assert.DoesNotContain("hibernation", resolved);
        Assert.DoesNotContain("defrag-C", resolved);
        Assert.DoesNotContain("component-resetbase", resolved);
        Assert.Contains("user-temp", resolved);
        Assert.Contains("recycle-bin", resolved);
    }

    [Fact]
    public void An_unknown_profile_id_gives_the_Standard_set_instead_of_throwing()
    {
        var catalog = Synthetic();

        var resolved = CleanupProfileRules.Resolve("user:gone", catalog, null);

        Assert.Equal(CleanupProfileRules.Resolve(CleanupProfileIds.Standard, catalog, null), resolved);
    }

    [Fact]
    public void Built_in_ids_are_recognised_and_user_ids_are_not()
    {
        Assert.True(CleanupProfileIds.IsBuiltIn(CleanupProfileIds.Standard));
        Assert.True(CleanupProfileIds.IsBuiltIn(CleanupProfileIds.Thorough));
        Assert.False(CleanupProfileIds.IsBuiltIn(null));
        Assert.False(CleanupProfileIds.IsBuiltIn(CleanupProfileIds.NewUserId()));
        Assert.StartsWith("user:", CleanupProfileIds.NewUserId());
    }

    [Fact]
    public void Every_catalogue_row_is_judged()
    {
        var catalog = CleanupCatalog.Build();

        foreach (var target in catalog)
        {
            var standard = Record.Exception(() => CleanupProfileRules.InStandard(target));
            var thorough = Record.Exception(() => CleanupProfileRules.InThorough(target));
            Assert.Null(standard);
            Assert.Null(thorough);
        }

        foreach (var profileId in new[] { CleanupProfileIds.Standard, CleanupProfileIds.Thorough })
        {
            var ids = CleanupProfileRules.Resolve(profileId, catalog, null);
            var risky = catalog.Where(t => t.RiskLevel == CleanupRiskLevel.Risky).Select(t => t.Id);
            Assert.Empty(ids.Intersect(risky));
        }

        // Nothing in the real catalogue puts the component store or a drive row into Standard.
        var standardIds = CleanupProfileRules.Resolve(CleanupProfileIds.Standard, catalog, null);
        Assert.DoesNotContain(catalog, t => standardIds.Contains(t.Id)
            && (t.Kind is CleanupKind.SystemRepair or CleanupKind.Defragmentation));
    }

    [Fact]
    public void Standard_is_the_default_selection_of_the_catalogue()
    {
        var catalog = CleanupCatalog.Build();

        var standard = CleanupProfileRules.Resolve(CleanupProfileIds.Standard, catalog, null);

        // "Default" and Standard are one set: every default-on row is a Standard row.
        Assert.Empty(catalog.Where(t => t.DefaultEnabled).Select(t => t.Id).Except(standard));
    }

    [Fact]
    public void No_browser_row_is_in_Standard_or_Thorough()
    {
        CleanupCatalog.BrowsersForTest.Value =
        [
            new InstalledBrowser("edge", "Microsoft Edge", BrowserFamily.Chromium, ["msedge"],
                [new BrowserProfile("Default", @"C:\fake\Default", @"C:\fake\Default")]),
        ];
        try
        {
            var catalog = CleanupCatalog.Build();
            var browserIds = catalog.Where(t => t.Kind == CleanupKind.BrowserData).Select(t => t.Id).ToList();
            Assert.NotEmpty(browserIds);

            foreach (var profileId in new[] { CleanupProfileIds.Standard, CleanupProfileIds.Thorough })
                Assert.Empty(CleanupProfileRules.Resolve(profileId, catalog, null).Intersect(browserIds));
        }
        finally
        {
            CleanupCatalog.BrowsersForTest.Value = null;
        }
    }
}

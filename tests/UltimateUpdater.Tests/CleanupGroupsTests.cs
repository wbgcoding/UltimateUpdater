using UltimateUpdater.Services.Cleanup;
using Xunit;

namespace UltimateUpdater.Tests;

/// <summary>
/// Every real catalogue entry has to land in exactly one dialog group, or it silently
/// falls out of the list a user actually sees. Same "a new entry must be reviewed" discipline
/// <c>CleanupSafetyTests</c> already applies to the deletion gate.
/// </summary>
public class CleanupGroupsTests
{
    [Fact]
    public void Every_catalogue_target_has_a_group()
    {
        foreach (var target in CleanupCatalog.Build())
        {
            Assert.True(
                CleanupGroups.For(target) is not null,
                $"'{target.Id}' has no group mapping in CleanupGroups, add one before it ships.");
        }
    }

    /// <summary>The risk dot's tooltip reads "level: consequence"; a consequence that repeats the row's own description says nothing new.</summary>
    [Fact]
    public void No_catalogue_target_reuses_its_description_as_its_consequence()
    {
        foreach (var target in CleanupCatalog.Build())
            Assert.NotEqual(target.DescriptionKey, target.ConsequenceKey);
    }

    [Fact]
    public void Every_registry_category_lands_in_the_registry_group()
    {
        foreach (var target in CleanupCatalog.Build().Where(t => t.Kind == CleanupKind.RegistryCleanup))
            Assert.Equal(CleanupGroupKey.Registry, CleanupGroups.For(target));
    }

    /// <summary>
    /// After a run each section reports what IT freed, so the result can be read where
    /// the work was chosen instead of only as one figure in the ring.
    /// </summary>
    [Fact]
    public void A_group_reports_the_sum_of_what_its_own_targets_freed()
    {
        var first = Item("user-temp");
        var second = Item("windows-temp");
        var group = new CleanupGroupViewModel(CleanupGroupKey.TempFiles, [first, second]);

        Assert.Equal(0, group.FreedBytes);

        first.FreedBytes = 1024 * 1024;
        second.FreedBytes = 3 * 1024 * 1024;

        Assert.Equal(4 * 1024 * 1024, group.FreedBytes);
        Assert.Contains("4", group.FreedText);
    }

    private static CleanupItemViewModel Item(string id) =>
        new(new CleanupTarget(
            id, "x", "y", CleanupKind.Directories, DefaultEnabled: true,
            RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x"), () => { });

    private static CleanupItemViewModel Item(string id, CleanupKind kind) =>
        new(new CleanupTarget(
            id, "x", "y", kind, DefaultEnabled: true,
            RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x"), () => { });

    /// <summary>
    /// Systemreparatur (DISM + sfc) can never report a size, summing two unknown-size targets always
    /// lands on exactly zero, and printing "0,0 B" would look like a measurement rather than "not
    /// measurable". A mixed group (Windows-Wartung: disk-cleanup next to real byte counts)
    /// must keep showing the known sum.
    /// </summary>
    [Fact]
    public void A_group_of_only_unknown_size_targets_shows_no_size()
    {
        var group = new CleanupGroupViewModel(
            CleanupGroupKey.SystemRepair,
            [Item("system-repair-dism", CleanupKind.SystemRepair), Item("system-repair-sfc", CleanupKind.SystemRepair)]);

        Assert.False(group.ShowsSize);
    }

    /// <summary>The two component store targets sit under Windows maintenance, beside the other
    /// Windows-owned housekeeping; system repair keeps exactly DISM and sfc.</summary>
    [Fact]
    public void The_component_store_targets_sit_under_windows_maintenance_and_repair_keeps_dism_and_sfc()
    {
        var byId = CleanupCatalog.Build().ToDictionary(t => t.Id);

        Assert.Equal(CleanupGroupKey.WindowsMaintenance, CleanupGroups.For(byId["component-cleanup"]));
        Assert.Equal(CleanupGroupKey.WindowsMaintenance, CleanupGroups.For(byId["component-resetbase"]));
        Assert.Equal(CleanupGroupKey.SystemRepair, CleanupGroups.For(byId["system-repair-dism"]));
        Assert.Equal(CleanupGroupKey.SystemRepair, CleanupGroups.For(byId["system-repair-sfc"]));
    }

    /// <summary>Only the component cleanup card carries the analysis block.</summary>
    [Fact]
    public void Only_the_component_cleanup_card_carries_the_component_store_analysis()
    {
        var byId = CleanupCatalog.Build().ToDictionary(t => t.Id);

        Assert.True(new CleanupItemViewModel(byId["component-cleanup"], () => { }).IsComponentCleanup);
        Assert.False(new CleanupItemViewModel(byId["component-resetbase"], () => { }).IsComponentCleanup);
        Assert.False(new CleanupItemViewModel(byId["system-repair-dism"], () => { }).IsComponentCleanup);
    }

    /// <summary>Ticking a cookies or sessions row means a logout from websites, so the browser section says so
    /// in its header, live, and stays quiet for the harmless rows.</summary>
    [Fact]
    public void The_browser_group_warns_only_while_cookies_or_sessions_are_ticked()
    {
        var edge = new InstalledBrowser("edge", "Microsoft Edge", BrowserFamily.Chromium, ["msedge"], []);
        var rows = CleanupCatalog.BrowserTargets([edge]).Select(t => new CleanupItemViewModel(t, () => { })).ToList();
        var group = new CleanupGroupViewModel(CleanupGroupKey.Browser, rows);
        var changed = new List<string?>();
        group.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        CleanupItemViewModel Row(BrowserDataKind kind) => rows.Single(r => r.Target.Browser!.Kind == kind);

        Assert.False(group.ShowsBrowserWarning);

        Row(BrowserDataKind.Cache).IsSelected = true;
        Row(BrowserDataKind.History).IsSelected = true;
        Assert.False(group.ShowsBrowserWarning);

        Row(BrowserDataKind.Cookies).IsSelected = true;
        Assert.True(group.ShowsBrowserWarning);
        Assert.Contains(nameof(CleanupGroupViewModel.ShowsBrowserWarning), changed);

        Row(BrowserDataKind.Cookies).IsSelected = false;
        Row(BrowserDataKind.Sessions).IsSelected = true;
        Assert.True(group.ShowsBrowserWarning);

        Row(BrowserDataKind.Sessions).IsSelected = false;
        Assert.False(group.ShowsBrowserWarning);

        // Another section never shows it, even with the same rows ticked.
        var other = new CleanupGroupViewModel(CleanupGroupKey.Caches, rows);
        Row(BrowserDataKind.Cookies).IsSelected = true;
        Assert.False(other.ShowsBrowserWarning);
    }

    [Fact]
    public void A_mixed_group_still_shows_the_known_size()
    {
        var group = new CleanupGroupViewModel(
            CleanupGroupKey.WindowsMaintenance,
            [Item("disk-cleanup", CleanupKind.DiskCleanup), Item("windows-update-cache", CleanupKind.Directories)]);

        Assert.True(group.ShowsSize);
    }

    /// <summary>A single leftover registry entry reads "1 entry", not the grammatically wrong
    /// "1 entries", the plural resource key was only ever exercised with counts &gt; 1 before.</summary>
    [Fact]
    public void A_single_registry_entry_uses_the_singular_wording()
    {
        var item = Item("registry-leftover", CleanupKind.RegistryCleanup);
        item.Files = 1;
        Assert.Equal(string.Format(LocalizationService.Instance["CleanupRegistryEntryCountOne"], 1), item.SizeText);

        item.Files = 2;
        Assert.Equal(string.Format(LocalizationService.Instance["CleanupRegistryEntryCount"], 2), item.SizeText);
    }

    /// <summary>Same singular/plural distinction one level up, where the group sums its rows' <see
    /// cref="CleanupItemViewModel.Files"/> for the registry-only size text.</summary>
    [Fact]
    public void A_registry_group_summing_to_one_entry_uses_the_singular_wording()
    {
        var only = Item("registry-leftover", CleanupKind.RegistryCleanup);
        only.Files = 1;
        var group = new CleanupGroupViewModel(CleanupGroupKey.Registry, [only]);

        Assert.Equal(string.Format(LocalizationService.Instance["CleanupRegistryEntryCountOne"], 1), group.SizeText);
    }

    /// <summary>"1 of 1 area selected", not "1 of 1 areas selected", the plural agrees with the VISIBLE
    /// total, which can itself be exactly 1 once the risk-level filter narrows the group down.</summary>
    [Fact]
    public void A_group_with_exactly_one_visible_area_uses_the_singular_wording()
    {
        var only = Item("user-temp");
        var group = new CleanupGroupViewModel(CleanupGroupKey.TempFiles, [only]);

        Assert.Equal(
            string.Format(LocalizationService.Instance["CleanupSelectedCountOne"], group.SelectedCount, 1),
            group.SelectedCountText);
    }

    /// <summary>A ticked drive optimisation row is outside the group toggle, so it must stay outside the
    /// header count as well: otherwise the header reads more areas selected than it lists.</summary>
    [Fact]
    public void A_ticked_drive_optimisation_row_is_not_counted_in_the_group_header()
    {
        var temp = Item("user-temp");
        var defrag = Item("defrag-C", CleanupKind.Defragmentation);
        temp.IsSelected = true;
        defrag.IsSelected = true;
        var group = new CleanupGroupViewModel(CleanupGroupKey.WindowsMaintenance, [temp, defrag]);

        Assert.Equal(1, group.SelectedCount);
        Assert.Equal(
            string.Format(LocalizationService.Instance["CleanupSelectedCountOne"], 1, 1),
            group.SelectedCountText);
        Assert.Equal(true, group.IsSelected);
    }

    /// <summary>Zero items selected among several visible ones must show the header checkbox UNCHECKED,
    /// not indeterminate, the tri-state switch only ever compared <c>SelectedCount</c> against the full
    /// <c>VisibleCount</c>, with no explicit zero case, so "none selected" fell through to the same
    /// <c>null</c> (indeterminate) result as "some selected".</summary>
    [Fact]
    public void A_group_with_nothing_selected_shows_unchecked_not_indeterminate()
    {
        var first = Item("user-temp");
        var second = Item("windows-temp");
        first.IsSelected = false;
        second.IsSelected = false;
        var group = new CleanupGroupViewModel(CleanupGroupKey.TempFiles, [first, second]);

        Assert.Equal(false, group.IsSelected);
    }

    /// <summary>A row the run skips for missing admin rights frees nothing, so the group header must neither
    /// add its size nor count it as chosen while there are no admin rights.</summary>
    [Fact]
    public void An_admin_only_row_is_left_out_of_the_group_totals_while_unelevated()
    {
        var temp = Item("user-temp");
        var cache = new CleanupItemViewModel(
            new CleanupTarget(
                "update-cache", "x", "y", CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x", NeedsElevation: true)
            { AdminOnlyDelete = true },
            () => { });
        temp.Bytes = 10 * 1024 * 1024;
        cache.Bytes = 282 * 1024 * 1024;
        var elevated = false;
        var group = new CleanupGroupViewModel(
            CleanupGroupKey.WindowsMaintenance, [temp, cache],
            skipsForMissingAdmin: item => CleanupService.SkipsWithoutAdmin(item.Target, elevated));

        Assert.Equal(10 * 1024 * 1024, group.SelectedBytes);
        Assert.Equal(1, group.SelectedCount);
        Assert.Equal(true, group.IsSelected);
        Assert.True(cache.ShowsElevationCapsule);

        elevated = true;
        var changed = new List<string?>();
        group.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        group.RefreshAdminDependentTotals();

        Assert.Equal(292 * 1024 * 1024, group.SelectedBytes);
        Assert.Equal(2, group.SelectedCount);
        Assert.Contains(nameof(CleanupGroupViewModel.ChosenSizeText), changed);
        Assert.Contains(nameof(CleanupGroupViewModel.SelectedCountText), changed);
    }

    /// <summary>The confirmation lists every ticked row of the group, so a header that counts none of them (a ticked
    /// row skipped for missing admin rights, or one outside the group toggle) must not read plain "off".</summary>
    [Fact]
    public void A_group_whose_only_ticked_rows_are_not_counted_shows_indeterminate_not_off()
    {
        var temp = Item("user-temp");
        var cache = new CleanupItemViewModel(
            new CleanupTarget(
                "update-cache", "x", "y", CleanupKind.Directories, DefaultEnabled: true,
                RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x", NeedsElevation: true)
            { AdminOnlyDelete = true },
            () => { });
        var defrag = Item("defrag-C", CleanupKind.Defragmentation);
        var elevated = false;
        var group = new CleanupGroupViewModel(
            CleanupGroupKey.WindowsMaintenance, [temp, cache, defrag],
            skipsForMissingAdmin: item => CleanupService.SkipsWithoutAdmin(item.Target, elevated));
        temp.IsSelected = false;
        cache.IsSelected = false;
        defrag.IsSelected = false;
        Assert.Equal(false, group.IsSelected);

        var changed = new List<string?>();
        group.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        cache.IsSelected = true;
        Assert.Equal(0, group.SelectedCount);
        Assert.Null(group.IsSelected);
        Assert.Contains(nameof(CleanupGroupViewModel.IsSelected), changed);

        cache.IsSelected = false;
        defrag.IsSelected = true;
        Assert.Null(group.IsSelected);

        defrag.IsSelected = false;
        Assert.Equal(false, group.IsSelected);

        // With admin rights the skipped row counts again and the header agrees with it.
        cache.IsSelected = true;
        elevated = true;
        group.RefreshAdminDependentTotals();
        Assert.Equal(1, group.SelectedCount);
        Assert.NotEqual(false, group.IsSelected);
    }

    /// <summary>Every group actually named in the dialog order has at least one real catalogue entry,
    /// an empty group would be a header over nothing.</summary>
    [Fact]
    public void Every_group_in_the_display_order_has_at_least_one_member()
    {
        var byKey = CleanupCatalog.Build()
            .Select(CleanupGroups.For)
            .Where(key => key is not null)
            .Select(key => key!.Value)
            .ToHashSet();

        // The custom tasks section is filled from the user's own tasks, never from the built-in catalog.
        foreach (var key in CleanupGroups.Order.Where(k => k != CleanupGroupKey.CustomTasks))
            Assert.Contains(key, byKey);
    }

    [Fact]
    public void Leftover_programs_and_old_python_are_in_programs_and_leftovers()
    {
        var byId = CleanupCatalog.Build().ToDictionary(t => t.Id);

        Assert.Equal(CleanupGroupKey.ProgramsAndLeftovers, CleanupGroups.For(byId["leftover-programs"]));
        Assert.Equal(CleanupGroupKey.ProgramsAndLeftovers, CleanupGroups.For(byId["old-python-versions"]));
        Assert.Equal(CleanupGroupKey.Caches, CleanupGroups.For(byId["pip-install-leftovers"]));
    }

    [Fact]
    public void The_own_data_rows_are_in_their_own_group_and_follow_each_other()
    {
        var ids = CleanupCatalog.Build().Select(t => t.Id).ToList();
        string[] own = ["app-own-logs", "app-own-crash-dumps", "app-own-icon-cache", "app-own-registry-backups", "app-own-driver-backups"];
        var byId = CleanupCatalog.Build().ToDictionary(t => t.Id);

        foreach (var id in own)
            Assert.Equal(CleanupGroupKey.UltimateUpdater, CleanupGroups.For(byId[id]));
        Assert.Equal(own, ids.Skip(ids.IndexOf(own[0])).Take(own.Length));
        Assert.Equal(own.Order(), byId.Values.Where(t => CleanupGroups.For(t) == CleanupGroupKey.UltimateUpdater).Select(t => t.Id).Order());
    }

    [Fact]
    public void Drive_optimisation_is_in_maintenance_and_repair()
    {
        var defrag = new CleanupTarget(
            "defrag-x", "x", "y", CleanupKind.Defragmentation, DefaultEnabled: false,
            RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "x", NeedsElevation: true);

        Assert.Equal(CleanupGroupKey.SystemRepair, CleanupGroups.For(defrag));
    }

    /// <summary>The section that frees no space is last of the built-in ones (the user's own tasks follow), and says so instead of showing a size.</summary>
    [Fact]
    public void Maintenance_and_repair_is_last_and_carries_the_no_space_hint()
    {
        Assert.Equal(CleanupGroupKey.CustomTasks, CleanupGroups.Order[^1]);
        Assert.Equal(CleanupGroupKey.UltimateUpdater, CleanupGroups.Order[^2]);
        Assert.Equal(CleanupGroupKey.SystemRepair, CleanupGroups.Order[^3]);
        Assert.True(
            CleanupGroups.Order.ToList().IndexOf(CleanupGroupKey.ProgramsAndLeftovers)
            < CleanupGroups.Order.ToList().IndexOf(CleanupGroupKey.Drivers));

        var repair = new CleanupGroupViewModel(CleanupGroupKey.SystemRepair, [Item("defrag-C", CleanupKind.Defragmentation)]);
        var temp = new CleanupGroupViewModel(CleanupGroupKey.TempFiles, [Item("user-temp")]);
        Assert.True(repair.ShowsNoSpaceHint);
        Assert.False(repair.ShowsSize);
        Assert.False(temp.ShowsNoSpaceHint);
        Assert.False(string.IsNullOrWhiteSpace(repair.NoSpaceHintText));
    }
}

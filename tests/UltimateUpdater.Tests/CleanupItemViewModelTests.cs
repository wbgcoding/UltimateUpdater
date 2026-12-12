using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.Tests;

/// <summary>Row-level state of a cleanup card.</summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupItemViewModelTests
{
    [Fact]
    public void Consequence_line_shows_only_for_ticked_non_safe_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            var targets = CleanupCatalog.Build();
            var safe = new CleanupItemViewModel(targets.First(t => t.RiskLevel == CleanupRiskLevel.Safe), () => { });
            var considered = new CleanupItemViewModel(
                targets.First(t => t.RiskLevel == CleanupRiskLevel.Considered && !string.IsNullOrWhiteSpace(LocalizationService.Instance[t.ConsequenceKey])),
                () => { });
            var risky = new CleanupItemViewModel(
                targets.First(t => t.RiskLevel == CleanupRiskLevel.Risky && !string.IsNullOrWhiteSpace(LocalizationService.Instance[t.ConsequenceKey])),
                () => { });

            foreach (var item in new[] { safe, considered, risky })
                item.IsSelected = false;

            Assert.False(safe.ShowsConsequenceLine);
            Assert.False(considered.ShowsConsequenceLine);
            Assert.False(risky.ShowsConsequenceLine);

            var raised = new List<string?>();
            considered.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            safe.IsSelected = true;
            considered.IsSelected = true;
            risky.IsSelected = true;

            Assert.False(safe.ShowsConsequenceLine);
            Assert.True(considered.ShowsConsequenceLine);
            Assert.True(risky.ShowsConsequenceLine);
            Assert.Contains(nameof(CleanupItemViewModel.ShowsConsequenceLine), raised);

            considered.IsSelected = false;
            Assert.False(considered.ShowsConsequenceLine);
        });
    }

    /// <summary>The recycle bin text names the age limit in force and follows the setting.</summary>
    [Fact]
    public void Recycle_bin_description_shows_the_current_age()
    {
        WpfHarness.OnUiThread(() =>
        {
            var target = CleanupCatalog.Build().First(t => t.Kind == CleanupKind.RecycleBin);
            var item = new CleanupItemViewModel(target, () => { }, initialRecycleBinMinAgeDays: 45);
            string Expected(int days) => string.Format(
                System.Globalization.CultureInfo.CurrentUICulture,
                LocalizationService.Instance[target.DescriptionKey], days);

            Assert.Equal(Expected(45), item.Description);
            Assert.Contains("45", item.Description);

            var raised = new List<string?>();
            item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            item.RecycleBinMinAgeDays = 7;

            Assert.Contains(nameof(CleanupItemViewModel.Description), raised);
            Assert.Equal(Expected(7), item.Description);

            // Age filter off: the text keeps naming the last limit instead of "0 days".
            item.RecycleBinMinAgeDays = 0;
            Assert.Equal(Expected(7), item.Description);
        });
    }

    /// <summary>A completed measure whose only part is an empty folder (0 B) makes the row measured: "nothing found", never an empty or "not measured" cell.</summary>
    [Fact]
    public void Disk_cleanup_with_a_measured_empty_part_is_measured_and_says_nothing_found()
    {
        WpfHarness.OnUiThread(() =>
        {
            var target = CleanupCatalog.Build().First(t => t.Kind == CleanupKind.DiskCleanup);
            var item = new CleanupItemViewModel(target, () => { });
            Assert.False(item.ShowsNothingFound);

            item.IsAdminUnmeasured = false;
            item.SetEntries(
            [
                new CleanupEntry(@"C:\\x\\DO", "Delivery Optimization files", 0, 0, DateTimeOffset.MinValue, DateTimeOffset.MinValue, CleanupEntryType.Cache),
            ]);
            item.Bytes = 0;
            item.Files = 0;
            item.IsScanning = false;

            Assert.False(item.HasUnknownSize);
            Assert.True(item.ShowsNothingFound);
            Assert.False(item.ShowsAdminUnmeasured);
            Assert.True(item.HasSizeCell);
        });
    }

    /// <summary>Disk Cleanup has a size once a part is measured; its parts are information only and cannot be left out.</summary>
    [Fact]
    public void Disk_cleanup_shows_a_size_once_a_part_is_measured_and_its_parts_cannot_be_unticked()
    {
        WpfHarness.OnUiThread(() =>
        {
            var target = CleanupCatalog.Build().First(t => t.Kind == CleanupKind.DiskCleanup);
            var item = new CleanupItemViewModel(target, () => { });
            Assert.True(item.HasUnknownSize);
            Assert.False(item.EntriesSelectable);

            var raised = new List<string?>();
            item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            item.SetEntries(
            [
                new CleanupEntry(@"C:\\x\\DO", "Delivery Optimization files", 1500, 2, DateTimeOffset.MinValue, DateTimeOffset.MinValue, CleanupEntryType.Cache),
            ]);
            item.Bytes = 1500;
            item.IsScanning = false;

            Assert.False(item.HasUnknownSize);
            Assert.True(item.ShowsSize);
            Assert.Contains(nameof(CleanupItemViewModel.HasUnknownSize), raised);

            var entry = Assert.Single(item.Entries);
            Assert.True(entry.IsReadOnly);
            Assert.False(entry.CanToggle);
            Assert.False(entry.CanPermanentlyExclude);

            item.ToggleAllEntriesCommand.Execute(null);
            Assert.True(entry.IsSelected);
            Assert.Empty(item.ExcludedEntryPaths);

            item.SetEntries(null);
            Assert.True(item.HasUnknownSize);

            var folders = CleanupCatalog.Build().First(t => t.Kind == CleanupKind.Directories);
            var normal = new CleanupItemViewModel(folders, () => { });
            normal.SetEntries(
            [
                new CleanupEntry(@"C:\\x\\a", "a", 10, 1, DateTimeOffset.MinValue, DateTimeOffset.MinValue, CleanupEntryType.Cache),
            ]);
            Assert.True(normal.EntriesSelectable);
            Assert.True(Assert.Single(normal.Entries).CanToggle);
        });
    }

    /// <summary>A scan that could not size a row (the restore points sharing their volume with other shadow copies) reads as unknown, never as a made-up figure.</summary>
    [Fact]
    public void A_scan_that_could_not_size_the_row_leaves_it_unknown()
    {
        WpfHarness.OnUiThread(() =>
        {
            var target = CleanupCatalog.Build().First(t => t.Kind == CleanupKind.RestorePoints);
            var item = new CleanupItemViewModel(target, () => { }) { Bytes = 0, IsScanning = false };
            Assert.False(item.HasUnknownSize);

            var raised = new List<string?>();
            item.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            item.SizeUnknownByScan = true;

            Assert.True(item.HasUnknownSize);
            Assert.Contains(nameof(CleanupItemViewModel.HasUnknownSize), raised);

            item.SizeUnknownByScan = false;
            Assert.False(item.HasUnknownSize);
        });
    }

    /// <summary>Quarantined leftovers free nothing: the row names them as moved, not as freed.</summary>
    [Fact]
    public void A_row_that_only_quarantined_bytes_names_them_as_moved_not_freed()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");
            var target = CleanupCatalog.Build().First(t => t.Kind == CleanupKind.LeftoverInstalls);
            var item = new CleanupItemViewModel(target, () => { });
            Assert.Equal(ByteSize.Format(0), item.ProgressText);

            item.QuarantinedBytes = 1024 * 1024;

            Assert.Equal(0, item.FreedBytes);
            Assert.Contains("quarantine", item.ProgressText);
            Assert.Contains("1", item.ProgressText);

            item.FreedBytes = 500;
            Assert.DoesNotContain("quarantine", item.ProgressText);
        });
    }
}

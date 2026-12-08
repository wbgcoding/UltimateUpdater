using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The old .NET rows start unticked: a setup is removed only when the user ticks it.</summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupOldDotnetViewModelTests
{
    private static CleanupEntry Entry(string path, long bytes) =>
        new(path, path, bytes, 0, DateTimeOffset.MinValue, DateTimeOffset.MinValue, CleanupEntryType.InstallLeftovers);

    [Fact]
    public void The_scanned_rows_start_unticked_and_only_a_ticked_row_is_confirmed()
    {
        WpfHarness.OnUiThread(() =>
        {
            var target = CleanupCatalog.Build().Single(t => t.Kind == CleanupKind.OldDotnetVersions);
            var item = new CleanupItemViewModel(target, () => { });

            item.SetEntries([Entry(@"C:\dotnet\sdk\8.0.100", 1000), Entry(@"C:\dotnet\sdk\8.0.101", 500)]);

            Assert.All(item.Entries, e => Assert.False(e.IsSelected));
            Assert.Empty(item.ConfirmedEntryPathsForRun!);

            item.Entries[0].IsSelected = true;

            Assert.Equal([@"C:\dotnet\sdk\8.0.100"], item.ConfirmedEntryPathsForRun!);
        });
    }

    [Fact]
    public void The_rows_run_in_the_registry_lane()
    {
        Assert.Equal(CleanupViewModel.CleanupLane.Registry, CleanupViewModel.LaneFor(CleanupKind.OldDotnetVersions));
    }
}

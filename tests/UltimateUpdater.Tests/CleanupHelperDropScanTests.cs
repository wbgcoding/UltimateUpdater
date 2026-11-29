using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>An open scan whose helper never delivers must not leave the admin rows showing their old
/// figure as if it were just measured.</summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class CleanupHelperDropScanTests : IDisposable
{
    private readonly List<string> _folders = [];

    public void Dispose()
    {
        foreach (var folder in _folders)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a late settings save may still hold a file; a leftover temp folder is harmless
            }
        }
    }

    private string NewTempFolder(string prefix)
    {
        var folder = Directory.CreateTempSubdirectory(prefix).FullName;
        _folders.Add(folder);
        return folder;
    }

    private sealed class QuietCleanupService(LoggingService logging) : CleanupService(logging)
    {
        public override Task<CleanupScanResult> ScanAsync(
            CleanupTarget target, CancellationToken cancellationToken, int recycleBinMinAgeDays = 0) =>
            Task.FromResult(new CleanupScanResult(0, 0, 0));
    }

    [Fact]
    public async Task Admin_rows_the_helper_never_measured_do_not_keep_their_old_figure_in_an_open_scan()
    {
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;

        var logging = new LoggingService();
        var host = new ElevatedHost(logging);
        host.SetRunningForTest(true);

        // Reported as running, but the job never reaches it.
        host.EnsureStartedOverrideForTest = _ => Task.FromResult(false);
        var settings = new SettingsService(
            logging, Path.Combine(NewTempFolder("wu-helper-drop-"), "settings.json"));
        var viewModel = new CleanupViewModel(new QuietCleanupService(logging), logging, settings, elevated: host);
        WpfHarness.WaitForCleanupCatalog(viewModel);

        var admin = viewModel.Items.Where(i => i.Target.NeedsElevation).ToList();
        Assert.NotEmpty(admin);
        foreach (var row in admin)
            row.Bytes = 5_000;

        await viewModel.StartOpenScanAsync();

        Assert.All(admin, row =>
        {
            Assert.Equal(0, row.Bytes);
            Assert.False(row.IsScanning);
            Assert.True(row.ShowsElevationHint);
        });
    }

    /// <summary>A scan cancelled while the helper works (a run starting, or Cancel) must not wipe the rows the helper had not reached: the run cleans them from what the user confirmed.</summary>
    [Fact]
    public async Task A_cancelled_open_scan_keeps_the_figures_of_admin_rows_the_helper_had_not_reached()
    {
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;

        var logging = new LoggingService();
        var host = new ElevatedHost(logging);
        host.SetRunningForTest(true);
        var settings = new SettingsService(
            logging, Path.Combine(NewTempFolder("wu-helper-cancel-"), "settings.json"));
        var viewModel = new CleanupViewModel(new QuietCleanupService(logging), logging, settings, elevated: host);
        host.EnsureStartedOverrideForTest = _ =>
        {
            viewModel.CancelScan();
            return Task.FromResult(false);
        };
        WpfHarness.WaitForCleanupCatalog(viewModel);

        var admin = viewModel.Items.Where(i => i.Target.NeedsElevation).ToList();
        Assert.NotEmpty(admin);
        foreach (var row in admin)
            row.Bytes = 5_000;

        await viewModel.StartOpenScanAsync();

        Assert.All(admin, row =>
        {
            Assert.Equal(5_000, row.Bytes);
            Assert.False(row.IsScanning);
        });
    }
}

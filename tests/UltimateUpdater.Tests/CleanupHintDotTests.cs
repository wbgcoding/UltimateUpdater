using System.Collections.Concurrent;
using System.Net.Http;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>
/// The quiet dot on the main window's cleanup button: <see cref="CleanupHintRules"/> is pure, so every threshold is
/// tested directly; the view model part needs a real <see cref="MainViewModel"/> with a stand-in measuring service
/// (nothing reads the machine the tests run on) and a fake system drive.
/// </summary>
public class CleanupHintRulesTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Theory]
    [InlineData(0L, CleanupHintKind.None)]
    [InlineData(2 * Gb - 1, CleanupHintKind.None)]
    [InlineData(2 * Gb, CleanupHintKind.FreeableSpace)]
    [InlineData(40 * Gb, CleanupHintKind.FreeableSpace)]
    public void A_safe_total_of_two_gigabytes_or_more_shows_the_dot(long selected, CleanupHintKind expected) =>
        Assert.Equal(expected, CleanupHintRules.Evaluate(selected, 200 * Gb, 500 * Gb));

    [Theory]
    [InlineData(10 * Gb, 50 * Gb, CleanupHintKind.None)]
    [InlineData(10 * Gb - 1, 50 * Gb, CleanupHintKind.LowSpace)]
    [InlineData(50 * Gb, 500 * Gb, CleanupHintKind.None)]
    [InlineData(50 * Gb - 1, 500 * Gb, CleanupHintKind.LowSpace)]
    [InlineData(51 * Gb, 1000 * Gb, CleanupHintKind.LowSpace)]
    [InlineData(100 * Gb, 1000 * Gb, CleanupHintKind.None)]
    public void A_nearly_full_system_drive_shows_the_dot(long free, long total, CleanupHintKind expected) =>
        Assert.Equal(expected, CleanupHintRules.Evaluate(0, free, total));

    [Fact]
    public void A_low_drive_wins_over_a_big_freeable_total_in_the_wording() =>
        Assert.Equal(CleanupHintKind.LowSpace, CleanupHintRules.Evaluate(5 * Gb, 4 * Gb, 100 * Gb));

    [Fact]
    public void An_unreadable_drive_never_claims_it_is_full() =>
        Assert.Equal(CleanupHintKind.None, CleanupHintRules.Evaluate(0, null, null));
}

[Collection("wpf")]
[Trait("Layer", "UI")]
public class CleanupHintDotTests
{
    private const long Gb = 1024L * 1024 * 1024;

    /// <summary>Finds a fixed amount in "user-temp" and nothing anywhere else.</summary>
    private sealed class SizedCleanupService(LoggingService logging, long bytes) : CleanupService(logging)
    {
        public override Task<CleanupScanResult> ScanAsync(
            CleanupTarget target, CancellationToken cancellationToken, int recycleBinMinAgeDays = 0) =>
            Task.FromResult(target.Id == "user-temp" ? new CleanupScanResult(bytes, 10, 0) : new CleanupScanResult(0, 0, 0));
    }

    private static (MainViewModel ViewModel, SettingsService Settings) Create(long foundBytes, long freeBytes = 200 * Gb)
    {
        ElevationService.IsElevatedForTest.Value = false;
        Dialogs.SuppressInteractiveDialogs = true;

        var logging = new LoggingService();
        var settings = new SettingsService(logging, Path.Combine(
            TestTempRun.Create("wu-cleanup-hint-test-"), "settings.json"));
        settings.Current.Ui.Language = "en";

        var sources = MockUpdateSource.CreateAll();
        var history = new HistoryService(logging);
        var service = new SizedCleanupService(logging, foundBytes);

        var viewModel = new MainViewModel(
            settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
            new IconCacheService(logging), new InstallQueue(sources, settings, history, logging), history,
            new AutostartService(logging), new NotificationService(settings, logging),
            new Services.SelfUpdate.SelfUpdateService(
                new HttpClient(), logging, new Services.SelfUpdate.PublicUpdateChannel(logging)),
            sources)
        {
            CleanupPrescanAllowed = true,
            OnAcPowerOverride = () => true,
            CleanupServiceOverride = () => service,
            SystemDriveReader = () => new MainViewModel.SystemDriveSpace("C:", freeBytes, 1000 * Gb),
        };

        return (viewModel, settings);
    }

    private static void Pump(Task task)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = task.ContinueWith(
            _ => frame.Continue = false,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.FromCurrentSynchronizationContext());
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static void RunPrescan(MainViewModel viewModel)
    {
        Pump(viewModel.ScanCommand.ExecuteAsync(null));
        if (viewModel.CleanupPrescanTask is { } task)
            Pump(task);
    }

    [Fact]
    public void There_is_no_dot_before_anything_was_measured_on_a_roomy_drive()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = Create(foundBytes: 5 * Gb);

            viewModel.RefreshCleanupHint();

            Assert.False(viewModel.ShowsCleanupDot);
            Assert.Equal(string.Empty, viewModel.CleanupHintTooltipText);
        });
    }

    [Fact]
    public void A_prescan_that_finds_two_gigabytes_shows_the_dot_with_the_figure()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = Create(foundBytes: 3 * Gb);

            RunPrescan(viewModel);

            Assert.True(viewModel.ShowsCleanupDot);
            Assert.Equal(
                string.Format(LocalizationService.Instance["CleanupHintTooltip"], ByteSize.Format(3 * Gb)),
                viewModel.CleanupHintTooltipText);
        });
    }

    [Fact]
    public void A_prescan_that_finds_less_than_two_gigabytes_leaves_the_dot_off()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = Create(foundBytes: 2 * Gb - 1);

            RunPrescan(viewModel);

            Assert.False(viewModel.ShowsCleanupDot);
        });
    }

    [Fact]
    public void A_nearly_full_drive_shows_the_dot_with_the_low_space_text()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = Create(foundBytes: 0, freeBytes: 5 * Gb);

            viewModel.RefreshCleanupHint();

            Assert.True(viewModel.ShowsCleanupDot);
            Assert.Equal(
                string.Format(LocalizationService.Instance["CleanupHintTooltipLowSpace"], "C:", ByteSize.Format(5 * Gb)),
                viewModel.CleanupHintTooltipText);
        });
    }

    [Fact]
    public void The_off_switch_keeps_the_dot_away_and_turning_it_back_on_shows_it()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, settings) = Create(foundBytes: 0, freeBytes: 5 * Gb);
            settings.Current.CleanupHintOff = true;

            viewModel.RefreshCleanupHint();
            Assert.False(viewModel.ShowsCleanupDot);

            settings.Current.CleanupHintOff = false;
            viewModel.RefreshCleanupHint();
            Assert.True(viewModel.ShowsCleanupDot);
        });
    }

    [Fact]
    public void Opening_the_cleanup_window_clears_the_dot_for_the_rest_of_the_session()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = Create(foundBytes: 0, freeBytes: 5 * Gb);
            viewModel.RefreshCleanupHint();
            Assert.True(viewModel.ShowsCleanupDot);

            viewModel.NoteCleanupOpened();

            Assert.False(viewModel.ShowsCleanupDot);

            // Nothing that happens afterwards brings it back this session.
            viewModel.RefreshCleanupHint();
            Assert.False(viewModel.ShowsCleanupDot);
        });
    }

    [Fact]
    public void A_failing_drive_read_never_stops_the_check()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = Create(foundBytes: 0);
            viewModel.SystemDriveReader = () => throw new InvalidOperationException("boom");

            viewModel.RefreshCleanupHint();

            Assert.False(viewModel.ShowsCleanupDot);
        });
    }

    [Fact]
    public void The_tooltip_text_follows_a_language_switch()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _) = Create(foundBytes: 0, freeBytes: 5 * Gb);
            LocalizationService.Instance.Apply("de");
            viewModel.RefreshCleanupHint();
            var german = viewModel.CleanupHintTooltipText;

            var raised = new List<string?>();
            viewModel.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

            LocalizationService.Instance.Apply("en");
            viewModel.RefreshLocalizedText();

            Assert.Contains(nameof(viewModel.CleanupHintTooltipText), raised);
            Assert.NotEqual(german, viewModel.CleanupHintTooltipText);

            LocalizationService.Instance.Apply("de");
        });
    }
}

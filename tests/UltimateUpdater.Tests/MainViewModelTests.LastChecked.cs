using System.Globalization;
using System.Net.Http;
using UltimateUpdater.Services.SelfUpdate;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    /// <summary>A clock stuck on one instant that reads local time as UTC, so "today" and "yesterday" do not depend on the machine's zone.</summary>
    private sealed class UtcClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static MainViewModel BuildOver(
        SettingsService settings, IReadOnlyList<IUpdateSource> sources, TimeProvider? clock = null)
    {
        var logging = new LoggingService();
        var history = new HistoryService(logging);
        return new MainViewModel(
            settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
            new IconCacheService(logging), new InstallQueue(sources, settings, history, logging), history,
            new AutostartService(logging), new NotificationService(settings, logging),
            new SelfUpdateService(new HttpClient(), logging, new PublicUpdateChannel(logging)), sources,
            timeProvider: clock);
    }

    private static SettingsService NewSettings(out string path)
    {
        path = Path.Combine(TestTempRun.Create("wu-vm-test-"), "settings.json");
        var settings = new SettingsService(new LoggingService(), path);
        settings.Current.Ui.Language = "en";
        return settings;
    }

    [Fact]
    public void Last_checked_text_today_yesterday_older()
    {
        WpfHarness.OnUiThread(() =>
        {
            var now = new DateTimeOffset(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);
            var settings = NewSettings(out _);
            var viewModel = BuildOver(settings, [], new UtcClock(now));
            var loc = LocalizationService.Instance;
            var culture = CultureInfo.CurrentUICulture;

            // Never scanned: nothing to say.
            Assert.Equal(string.Empty, viewModel.LastCheckedText);
            Assert.False(viewModel.HasLastChecked);

            var today = now.AddHours(-3);
            settings.Current.Ui.LastScanCompleted = today;
            Assert.Equal(string.Format(loc["LastCheckedToday"], today.ToString("t", culture)), viewModel.LastCheckedText);
            Assert.True(viewModel.HasLastChecked);

            // Just before midnight the day before is "yesterday", whatever the hour.
            var yesterday = new DateTimeOffset(2026, 6, 9, 23, 30, 0, TimeSpan.Zero);
            settings.Current.Ui.LastScanCompleted = yesterday;
            Assert.Equal(string.Format(loc["LastCheckedYesterday"], yesterday.ToString("t", culture)), viewModel.LastCheckedText);

            var older = new DateTimeOffset(2026, 6, 7, 8, 15, 0, TimeSpan.Zero);
            settings.Current.Ui.LastScanCompleted = older;
            Assert.Equal(string.Format(loc["LastCheckedDate"], older.ToString("g", culture)), viewModel.LastCheckedText);
        });
    }

    [Fact]
    public void A_finished_scan_stamps_the_time_and_a_reset_clears_it()
    {
        WpfHarness.OnUiThread(() =>
        {
            var now = new DateTimeOffset(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);
            var settings = NewSettings(out _);
            var sources = new List<IUpdateSource> { new OneShotSource("npm", Item("eslint", "eslint", "npm")) };
            var viewModel = BuildOver(settings, sources, new UtcClock(now));

            Assert.False(viewModel.ShowLastChecked);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));

            Assert.Equal(now, settings.Current.Ui.LastScanCompleted);
            Assert.True(viewModel.ShowLastChecked);

            settings.Reset();
            Assert.Null(settings.Current.Ui.LastScanCompleted);
        });
    }

    [Fact]
    public void Value_survives_a_restart()
    {
        WpfHarness.OnUiThread(() =>
        {
            var settings = NewSettings(out var path);
            var sources = new List<IUpdateSource> { new OneShotSource("npm", Item("eslint", "eslint", "npm")) };
            var viewModel = BuildOver(settings, sources);
            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            var stamped = settings.Current.Ui.LastScanCompleted;
            Assert.NotNull(stamped);

            // Persist() defers the write; flush it before reading the file back.
            settings.Flush();
            var reloaded = new SettingsService(new LoggingService(), path);

            Assert.Equal(stamped, reloaded.Current.Ui.LastScanCompleted);
            Assert.False(string.IsNullOrEmpty(BuildOver(reloaded, sources).LastCheckedText));
        });
    }

    [Fact]
    public void A_source_pill_tooltip_names_when_it_was_checked()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateTwoSourceTable(out _);
            var pill = viewModel.ProviderStatuses.Single(p => p.SourceId == "winget");

            Assert.NotNull(pill.CheckedAt);
            var time = pill.CheckedAt!.Value.ToLocalTime().ToString("t", CultureInfo.CurrentUICulture);
            Assert.Contains(string.Format(LocalizationService.Instance["PillCheckedAt"], time), pill.TooltipText);
        });
    }
}

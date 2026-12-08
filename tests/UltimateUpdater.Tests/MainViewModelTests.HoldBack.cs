using System.Net.Http;
using System.Globalization;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.SelfUpdate;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    private static readonly DateTimeOffset HoldBackNow = new(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static UpdateItem PublishedItem(string id, DateTimeOffset? published, bool critical = false) => new()
    {
        Id = id,
        SourceId = "npm",
        Category = UpdateCategory.Software,
        Name = id,
        InstalledVersion = "1.1",
        AvailableVersion = "1.2",
        IsCritical = critical,
        PublishDate = published,
    };

    private static MainViewModel CreateHeldBack(int holdBackDays, params UpdateItem[] items)
    {
        var viewModel = Create(
            sources: [new OneShotSource("npm", items)],
            configureSettings: settings => settings.Install.HoldBackDays = holdBackDays,
            timeProvider: new FixedClock(HoldBackNow));
        Pump(viewModel.ScanCommand.ExecuteAsync(null));
        return viewModel;
    }

    /// <summary>A version younger than the chosen number of days is held back and says until when; an older one is not.</summary>
    [Fact]
    public void Young_version_is_held_back()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateHeldBack(7,
                PublishedItem("young", HoldBackNow.AddDays(-2)),
                PublishedItem("old", HoldBackNow.AddDays(-30)));

            var young = viewModel.Updates.Single(u => u.Name == "young");
            Assert.True(young.IsHeldBack);
            Assert.False(viewModel.Updates.Single(u => u.Name == "old").IsHeldBack);

            var until = HoldBackNow.AddDays(-2).AddDays(7).ToLocalTime().ToString("d", CultureInfo.CurrentUICulture);
            Assert.Contains(until, young.HeldBackTagTooltip);
        });
    }

    /// <summary>The rule needs the release date: a row without one is never held back, and neither is any row while the setting is off.</summary>
    [Fact]
    public void Unknown_date_is_never_held_back()
    {
        WpfHarness.OnUiThread(() =>
        {
            var undated = CreateHeldBack(14, PublishedItem("undated", null, critical: true));
            var row = undated.Updates.Single();
            Assert.False(row.IsHeldBack);
            Assert.True(row.IsSelected);

            var off = CreateHeldBack(0, PublishedItem("fresh", HoldBackNow.AddHours(-1)));
            Assert.False(off.Updates.Single().IsHeldBack);
        });
    }

    /// <summary>A held-back critical row starts unticked and is left out of the interval notification, but the user can still tick it by hand.</summary>
    [Fact]
    public void Held_back_is_not_preselected_nor_notified()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = CreateHeldBack(3,
                PublishedItem("held", HoldBackNow.AddDays(-1), critical: true),
                PublishedItem("settled", HoldBackNow.AddDays(-10), critical: true));

            var held = viewModel.Updates.Single(u => u.Name == "held");
            Assert.False(held.IsSelected);
            Assert.True(viewModel.Updates.Single(u => u.Name == "settled").IsSelected);

            held.IsSelected = true;
            Assert.True(held.IsSelected);

            var onlyHeld = ScheduledScanMessages(3, PublishedItem(NewId("held"), HoldBackNow.AddDays(-1)));
            Assert.Empty(onlyHeld);

            var mixedName = NewId("settled");
            var mixed = ScheduledScanMessages(3,
                PublishedItem(NewId("held"), HoldBackNow.AddDays(-1)),
                PublishedItem(mixedName, HoldBackNow.AddDays(-10)));
            var message = Assert.Single(mixed);
            Assert.Contains(mixedName, message);
            Assert.DoesNotContain("more", message);
        });
    }

    // A fresh id per call: the "already told about" memory is kept on disk and keyed by package and version.
    private static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    private static List<string> ScheduledScanMessages(int holdBackDays, params UpdateItem[] items)
    {
        var logging = new LoggingService();
        var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-vm-test-"), "settings.json"));
        settings.Current.Ui.Language = "en";
        settings.Current.SelfUpdate.Enabled = false;
        settings.Current.Install.HoldBackDays = holdBackDays;

        IReadOnlyList<IUpdateSource> sources = [new OneShotSource("npm", items)];
        var history = new HistoryService(logging);
        var notificationService = new NotificationService(settings, logging);
        var viewModel = new MainViewModel(
            settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
            new IconCacheService(logging), new InstallQueue(sources, settings, history, logging), history,
            new AutostartService(logging), notificationService,
            new SelfUpdateService(new HttpClient(), logging, new PublicUpdateChannel(logging)), sources,
            timeProvider: new FixedClock(HoldBackNow));

        var messages = new List<string>();
        notificationService.NotificationRequested += (_, message) => messages.Add(message);

        // The host being busy would hold every message back; the test is about which rows are announced.
        QuietMode.OverrideForTest = () => false;
        try
        {
            Pump(viewModel.RunScheduledScanAsync());
        }
        finally
        {
            QuietMode.OverrideForTest = null;
        }

        return messages;
    }
}

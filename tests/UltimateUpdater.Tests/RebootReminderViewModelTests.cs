using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>The restart question with its remind choices, through the view model.</summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class RebootReminderViewModelTests
{
    private static MainViewModel Create(ReminderClock clock)
    {
        var logging = new LoggingService();
        var folder = Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, "wu-remind-test-" + Guid.NewGuid().ToString("N"))).FullName;
        var settings = new SettingsService(logging, Path.Combine(folder, "settings.json"));
        settings.Current.Ui.Language = "en";

        var sources = MockUpdateSource.CreateAll();
        var history = new HistoryService(logging);

        return new MainViewModel(
            settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
            new IconCacheService(logging), new InstallQueue(sources, settings, history, logging), history,
            new AutostartService(logging), new NotificationService(settings, logging),
            new Services.SelfUpdate.SelfUpdateService(
                new System.Net.Http.HttpClient(), logging, new Services.SelfUpdate.PublicUpdateChannel(logging)),
            sources, timeProvider: clock);
    }

    private static NotificationService NotificationsOf(MainViewModel viewModel) =>
        (NotificationService)typeof(MainViewModel).GetField("_notifications",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(viewModel)!;

    [Fact]
    public void An_hour_reminder_raises_the_balloon_and_the_banner_once()
    {
        WpfHarness.OnUiThread(() =>
        {
            var clock = new ReminderClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
            var viewModel = Create(clock);
            viewModel.MainWindowVisibleOverride = () => true;
            viewModel.RebootChoiceOverride = _ => RebootChoice.RemindInHour;

            var balloons = 0;
            var handler = new Action<string, string>((_, _) => balloons++);
            var notifications = NotificationsOf(viewModel);
            notifications.NotificationRequested += handler;
            try
            {
                viewModel.ShowRebootNotice(1);
                viewModel.ShowRebootDialogIfNeeded(["Git"]);

                Assert.Equal(new DateTimeOffset(2026, 12, 6, 13, 0, 0, TimeSpan.Zero), viewModel.RebootReminderDueAt);
                Assert.True(viewModel.HasRebootReminderNote);

                // The user closed the banner meanwhile: the reminder brings it back.
                viewModel.DismissRebootNoticeCommand.Execute(null);
                Assert.False(viewModel.RebootRequiredNotice);

                clock.Advance(TimeSpan.FromHours(1));
                clock.Advance(TimeSpan.FromHours(1));

                Assert.Equal(1, balloons);
                Assert.True(viewModel.RebootRequiredNotice);
                Assert.False(viewModel.HasRebootReminderNote);
                Assert.Null(viewModel.RebootReminderDueAt);
            }
            finally
            {
                notifications.NotificationRequested -= handler;
            }
        });
    }

    [Fact]
    public void The_evening_link_in_the_banner_sets_eight_in_the_evening()
    {
        WpfHarness.OnUiThread(() =>
        {
            var clock = new ReminderClock(new DateTimeOffset(2026, 12, 6, 19, 30, 0, TimeSpan.Zero));
            var viewModel = Create(clock);
            viewModel.ShowRebootNotice(2);

            viewModel.RemindRebootInEveningCommand.Execute(null);

            Assert.Equal(new DateTimeOffset(2026, 12, 7, 20, 0, 0, TimeSpan.Zero), viewModel.RebootReminderDueAt);
            Assert.Contains(":", viewModel.RebootReminderNote);
        });
    }

    [Fact]
    public void A_hidden_window_gets_the_balloon_without_the_banner()
    {
        WpfHarness.OnUiThread(() =>
        {
            var clock = new ReminderClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
            var viewModel = Create(clock);
            viewModel.MainWindowVisibleOverride = () => false;
            viewModel.ShowRebootNotice(1);
            viewModel.DismissRebootNoticeCommand.Execute(null);
            viewModel.RemindRebootInHourCommand.Execute(null);

            var balloons = 0;
            var handler = new Action<string, string>((_, _) => balloons++);
            var notifications = NotificationsOf(viewModel);
            notifications.NotificationRequested += handler;
            try
            {
                clock.Advance(TimeSpan.FromHours(1));
            }
            finally
            {
                notifications.NotificationRequested -= handler;
            }

            Assert.Equal(1, balloons);
            Assert.False(viewModel.RebootRequiredNotice);
        });
    }

    [Fact]
    public void Restart_now_goes_through_the_countdown()
    {
        var before = PowerActionPrompt.PromptOverride;
        try
        {
            WpfHarness.OnUiThread(() =>
            {
                var calls = new List<(PowerAction Action, string Reason)>();
                PowerActionPrompt.PromptOverride = (action, reason, _) =>
                {
                    calls.Add((action, reason));
                    return Task.FromResult(false);
                };

                var clock = new ReminderClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
                var viewModel = Create(clock);
                viewModel.MainWindowVisibleOverride = () => true;
                viewModel.RebootChoiceOverride = _ => RebootChoice.Now;

                viewModel.ShowRebootDialogIfNeeded(["Git", "Node.js"]);

                Assert.Equal([(PowerAction.Restart, "Git, Node.js")], calls);
                Assert.Null(viewModel.RebootReminderDueAt);
            });
        }
        finally
        {
            PowerActionPrompt.PromptOverride = before;
        }
    }

    [Fact]
    public void Closing_the_dialog_sets_no_reminder_and_no_countdown()
    {
        var before = PowerActionPrompt.PromptOverride;
        try
        {
            WpfHarness.OnUiThread(() =>
            {
                var countdowns = 0;
                PowerActionPrompt.PromptOverride = (_, _, _) =>
                {
                    countdowns++;
                    return Task.FromResult(false);
                };

                var clock = new ReminderClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
                var viewModel = Create(clock);
                viewModel.MainWindowVisibleOverride = () => true;
                viewModel.RebootChoiceOverride = _ => RebootChoice.Later;

                viewModel.ShowRebootDialogIfNeeded(["Git"]);

                Assert.Equal(0, countdowns);
                Assert.Null(viewModel.RebootReminderDueAt);
                Assert.Equal(0, clock.CreatedTimers);
            });
        }
        finally
        {
            PowerActionPrompt.PromptOverride = before;
        }
    }
}

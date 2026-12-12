#if DEBUG
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Views.Settings;

namespace UltimateUpdater.Review;

internal static partial class ReviewCatalog
{
    private const string SettingsArea = "settings";

    /// <summary>Navigation entry tag, and the id suffix a surface for that section gets.</summary>
    private static readonly (string Tag, string Id)[] SettingsSections =
    [
        ("ScanHeader", "scan"),
        ("InstallHeader", "install"),
        ("CleanupHeader", "cleanup"),
        ("DataHeader", "data"),
        ("NotifyHeader", "notify"),
        ("AppearanceHeader", "appearance"),
        ("StartupHeader", "startup"),
        ("UpdatesHeader", "updates"),
        ("AboutExpander", "about"),
    ];

    private static void AddSettings(List<ReviewSurface> list)
    {
        Add(list, "settings.top", SettingsArea, "Settings window as it opens", s => Task.FromResult(SettingsScene(s, null)));

        Add(list, "settings.search", SettingsArea, "Settings search results", s =>
        {
            var scene = SettingsScene(s, null);
            scene.AfterShown = async () =>
            {
                var window = (SettingsWindow)scene.Window;
                window.RebuildSearch();
                // A half-typed word in the language of the shot, so the list shows real matches in every language.
                window.SettingsSearchBox.Text = s.Language == "de" ? "wiederherst" : "restor";
                window.RefreshSearch();
                await ReviewPump.SettleAsync(300);

                // The result list is the filtered view of the settings: it lives in a popup window of its own, which
                // the window shot never contains, so it gets its own picture.
                if (window.SettingsSearchPopup.Child is FrameworkElement results)
                {
                    scene.Popups.Add(("results", results));
                    scene.AddCleanup(() => window.SettingsSearchPopup.IsOpen = false);
                }
            };
            return Task.FromResult(scene);
        });

        foreach (var (tag, id) in SettingsSections)
            Add(list, $"settings.{id}", SettingsArea, $"Settings, section {id}, every card opened", s => Task.FromResult(SettingsScene(s, tag)));

        Add(list, "settings-automation", SettingsArea, "Settings, Automation section from its header, every card opened and filled",
            s => Task.FromResult(SettingsScene(s, "AutomationHeader", SeedAutomation)));
        Add(list, "settings-automation-plans", SettingsArea, "Settings, cleanup plans, own task timers and kept-off programs, filled",
            s => Task.FromResult(SettingsScene(s, "AutomationHeader", SeedAutomation, "AutoCleanupCard")));
    }

    /// <summary>The Automation section with everything on it: update run with a list, an exclusion and a source,
    /// three cleanup plans of different schedule kinds, a timer for a task that is gone, two kept-off programs.</summary>
    private static void SeedAutomation(SettingsService settings)
    {
        var automation = settings.Current.Automation;
        automation.BackgroundTasks = true;
        automation.ScanSchedule = new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 12 };
        automation.Update.Enabled = true;
        automation.Update.Mode = AutomationMode.Automatic;
        automation.Update.Schedule = new AutomationSchedule { Kind = ScheduleKind.Weekly, Day = DayOfWeek.Wednesday, TimeOfDay = "18:30" };
        automation.Update.OnlyListed = true;
        automation.Update.ListedKeys = ["winget:Contoso.Editor", "winget:Fabrikam.Player"];
        automation.Update.ExcludedKeys = ["winget:Northwind.Suite"];

        automation.CleanupPlans =
        [
            new CleanupPlan
            {
                ProfileId = CleanupProfileIds.Standard,
                Schedule = new AutomationSchedule { Kind = ScheduleKind.Daily, TimeOfDay = "07:15" },
            },
            new CleanupPlan
            {
                ProfileId = CleanupProfileIds.Thorough,
                Mode = AutomationMode.Automatic,
                Schedule = new AutomationSchedule { Kind = ScheduleKind.Weekly, Day = DayOfWeek.Saturday, TimeOfDay = "22:00" },
            },
            new CleanupPlan
            {
                ProfileId = "user:deleted-profile",
                Enabled = false,
                Schedule = new AutomationSchedule { Kind = ScheduleKind.AtLogon, LogonDelayMinutes = 30 },
            },
        ];
        automation.CustomTaskTimers =
        [
            new CustomTaskTimer { TaskId = Guid.NewGuid().ToString(), Schedule = new AutomationSchedule { Kind = ScheduleKind.Off } },
        ];
        settings.Current.StartupManager.Pins =
        [
            new StartupPin { Location = "HKCU Run", Name = "Contoso Sync", PinnedAt = DateTimeOffset.UtcNow },
            new StartupPin { Location = "Startup folder", Name = "Fabrikam Player Helper With A Rather Long Name", PinnedAt = DateTimeOffset.UtcNow },
        ];
    }

    private static ReviewScene SettingsScene(
        ReviewSession session, string? sectionTag, Action<SettingsService>? seed = null, string? targetName = null)
    {
        var viewModel = session.NewSettingsViewModel(out _, seed);
        var window = new SettingsWindow(viewModel);
        var scene = new ReviewScene { Window = window, IsSettings = true };
        if (sectionTag is null)
            return scene;

        scene.AfterShown = async () =>
        {
            foreach (var expander in Descendants<Expander>(window).ToList())
                expander.IsExpanded = true;

            // The kept-off programs card stays collapsed until the startup manager exists; the review shows its rows anyway.
            if (seed is not null && window.FindName("StartupGuardCard") is FrameworkElement guard)
                guard.Visibility = Visibility.Visible;

            await ReviewPump.SettleAsync(900);
            if (targetName is not null)
            {
                window.ScrollToSection(targetName);
            }
            else
            {
                // Selects the entry as a click on it does; scrolling alone leaves the highlight where it was, because
                // the position only drives the highlight once a section list click has arrived.
                window.ScrollToSection(sectionTag);
            }

            await ReviewPump.SettleAsync(900);
        };
        return scene;
    }

    internal static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                yield return match;

            foreach (var nested in Descendants<T>(child))
                yield return nested;
        }
    }
}
#endif

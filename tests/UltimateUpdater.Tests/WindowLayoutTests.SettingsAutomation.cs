using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Views.Controls;
using UltimateUpdater.Views.Settings;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    private static readonly string[] AutomationCardNames =
    [
        "AutomationBackgroundCard", "AutomationScanCard", "AutoUpdateCard",
        "AutoCleanupCard", "CustomTaskTimersCard", "StartupGuardCard",
    ];

    /// <summary>Fills the settings so the Automatik section shows everything at once: the update run on with a
    /// list, an exclusion and a source, three cleanup plans (a different schedule kind each), a timer for
    /// a task that no longer exists, and two programs kept off at startup.</summary>
    private static void SeedAutomationSettings(SettingsService settings, string language)
    {
        LocalizationService.Instance.Apply(language);
        var automation = settings.Current.Automation;
        automation.BackgroundTasks = true;
        automation.ScanSchedule = new AutomationSchedule { Kind = ScheduleKind.Interval, IntervalHours = 12 };

        automation.Update.Enabled = true;
        automation.Update.Mode = AutomationMode.Automatic;
        automation.Update.Schedule = new AutomationSchedule { Kind = ScheduleKind.Weekly, Day = DayOfWeek.Wednesday, TimeOfDay = "18:30" };
        automation.Update.OnlyListed = true;
        automation.Update.ListedKeys = ["winget:Contoso.Editor", "winget:Fabrikam.Player"];
        automation.Update.ExcludedKeys = ["winget:Northwind.Suite"];
        automation.Update.SourceIds = ["winget"];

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

    /// <summary>A shown element is visible itself and through every ancestor (an unshown window has no
    /// IsVisible, so the Visibility chain is read by hand) and has a size.</summary>
    private static bool IsLaidOutAndShown(FrameworkElement element, DependencyObject stopAt)
    {
        DependencyObject? node = element;
        while (node is not null && !ReferenceEquals(node, stopAt))
        {
            if (node is UIElement { Visibility: not Visibility.Visible })
                return false;
            node = VisualTreeHelper.GetParent(node);
        }

        return element.ActualWidth > 0 && element.ActualHeight > 0;
    }

    private static double TextWidth(TextBlock block, double? maxWidth)
    {
        var formatted = new FormattedText(
            block.Text, CultureInfo.CurrentUICulture, block.FlowDirection,
            new Typeface(block.FontFamily, block.FontStyle, block.FontWeight, block.FontStretch),
            block.FontSize, Brushes.Black, 1.0);
        if (maxWidth is { } limit)
            formatted.MaxTextWidth = Math.Max(1, limit);
        return maxWidth is null ? formatted.WidthIncludingTrailingWhitespace : formatted.Height;
    }

    /// <summary>Every shown text on the page has room: a line that may not wrap is as wide as the text needs, a
    /// wrapping text is as tall as its wrapped lines, and nothing reaches past the right edge of the page.</summary>
    private static List<string> ClippedTexts(FrameworkElement page, double pageWidth)
    {
        var problems = new List<string>();
        foreach (var block in AllDescendants<TextBlock>(page))
        {
            if (string.IsNullOrEmpty(block.Text) || !IsLaidOutAndShown(block, page))
                continue;

            var label = $"'{block.Text.Replace('\n', ' ')}'";
            var noWrap = block.TextWrapping == TextWrapping.NoWrap;
            if (noWrap && TextWidth(block, null) > block.ActualWidth + 1.0)
                problems.Add($"{label} needs {TextWidth(block, null):0.#}px but has {block.ActualWidth:0.#}px");
            else if (!noWrap && TextWidth(block, block.ActualWidth) > block.ActualHeight + 1.0)
                problems.Add($"{label} wraps to {TextWidth(block, block.ActualWidth):0.#}px but is {block.ActualHeight:0.#}px tall");

            var right = block.TransformToAncestor(page).TransformBounds(new Rect(0, 0, block.ActualWidth, block.ActualHeight)).Right;
            if (right > pageWidth + 0.5)
                problems.Add($"{label} ends at {right:0.#}px of a {pageWidth:0.#}px page [{Chain(block, page)}]");
        }

        return problems;
    }

    /// <summary>The toggles, dropdowns and buttons that sit at the end of a row of a card (right aligned, not
    /// inside a nested drop-down list, not part of a schedule editor) end where their card's content ends.</summary>
    private static void AssertCardControlsShareTheRightEdge(FrameworkElement card)
    {
        var controls = AllDescendants<FrameworkElement>(card)
            .Where(c => c is Wpf.Ui.Controls.ToggleSwitch or ComboBox or Wpf.Ui.Controls.Button
                        && c.HorizontalAlignment == HorizontalAlignment.Right
                        && IsLaidOutAndShown(c, card)
                        && !HasAncestor<Expander>(c, card)
                        && !HasAncestor<ScheduleEditor>(c, card)
                        && !HasAncestor<ItemsControl>(c, card))
            .ToList();
        if (controls.Count < 2)
            return;

        AssertRightEdgesAlign(card, controls.ToArray());
    }

    private static string Chain(DependencyObject element, DependencyObject stopAt)
    {
        var names = new List<string>();
        var node = VisualTreeHelper.GetParent(element);
        while (node is not null && !ReferenceEquals(node, stopAt))
        {
            names.Add(node.GetType().Name + (node is FrameworkElement { Name.Length: > 0 } f ? "#" + f.Name : ""));
            node = VisualTreeHelper.GetParent(node);
        }

        return string.Join(" < ", names);
    }

    private static bool HasAncestor<T>(DependencyObject element, DependencyObject stopAt)
        where T : DependencyObject
    {
        var node = VisualTreeHelper.GetParent(element);
        while (node is not null && !ReferenceEquals(node, stopAt))
        {
            if (node is T)
                return true;
            node = VisualTreeHelper.GetParent(node);
        }

        return false;
    }

    /// <summary>The Automatik section with everything on it, in both languages and themes at a narrow and a wide
    /// window: no text clipped, the row controls on one right edge, a schedule editor of every kind,
    /// three cleanup plans and two kept-off programs.</summary>
    [Theory]
    [InlineData("en", "light", 760)]
    [InlineData("en", "dark", 760)]
    [InlineData("de", "light", 760)]
    [InlineData("de", "dark", 760)]
    [InlineData("en", "light", 1100)]
    [InlineData("en", "dark", 1100)]
    [InlineData("de", "light", 1100)]
    [InlineData("de", "dark", 1100)]
    public void Settings_automation_section_lays_out_without_clipping(string language, string theme, int width)
    {
        WpfHarness.OnUiThread(() =>
        {
            try
            {
                ApplyTheme(theme);
                var (window, scroll, _) = LayOutSettingsWindow(width, settings => SeedAutomationSettings(settings, language));
                var root = AllDescendants<AutomationSection>((FrameworkElement)scroll.Content).Single();

                // the cards that start collapsed or closed are opened, so their content is checked too
                var guard = FindByName<Border>(root, "StartupGuardCard")!;
                guard.Visibility = Visibility.Visible;
                foreach (var expander in AllDescendants<Expander>(root).ToList())
                    expander.IsExpanded = true;
                root.UpdateLayout();

                var viewModel = (SettingsViewModel)window.DataContext;
                Assert.Equal(3, viewModel.CleanupPlans.Count);
                Assert.Equal(2, viewModel.StartupPins.Count);
                Assert.Single(viewModel.CustomTaskTimers);

                var editors = AllDescendants<ScheduleEditor>(root).Where(e => IsLaidOutAndShown(e, root)).ToList();
                Assert.Equal(6, editors.Count);
                var kinds = editors.Select(e => ((AutomationScheduleViewModel)e.DataContext).Kind).Distinct().ToList();
                foreach (var kind in Enum.GetValues<ScheduleKind>())
                    Assert.Contains(kind, kinds);

                foreach (var name in AutomationCardNames)
                {
                    var card = FindByName<Border>(root, name);
                    Assert.NotNull(card);
                    Assert.True(IsLaidOutAndShown(card!, root), $"the card {name} was not laid out at {width}px");
                    AssertCardControlsShareTheRightEdge(card!);
                }

                // the texts of a row template bind through the row's own view model: a binding that finds nothing
                // leaves the title empty and nothing clips, so the titles are counted
                var shown = AllDescendants<TextBlock>(root).Where(t => IsLaidOutAndShown(t, root)).Select(t => t.Text).ToList();
                var loc = LocalizationService.Instance;
                Assert.Equal(3, shown.Count(t => t == loc["AutoCleanupProfile"]));
                Assert.Equal(4, shown.Count(t => t == loc["AutoCleanupTitle"]));  // the card title and one per plan
                Assert.Equal(5, shown.Count(t => t == loc["AutomationModeTitle"]));

                var problems = ClippedTexts(root, root.ActualWidth);
                Assert.True(problems.Count == 0,
                    $"Automatik section ({language}, {theme}, {width}px): " + string.Join("; ", problems.Take(12)));
            }
            finally
            {
                ApplyTheme("dark");
                LocalizationService.Instance.Apply("de");
            }
        });
    }
}

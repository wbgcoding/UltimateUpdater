using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The "manual only" symbol sits on the centre line of its row's title (within 1 px), only rows the headless rule skips carry it, and it stays inside the card.</summary>
    [Theory]
    [InlineData("en", "light")]
    [InlineData("en", "dark")]
    [InlineData("de", "light")]
    [InlineData("de", "dark")]
    public void Cleanup_not_automatic_marker_is_centred_with_the_title(string language, string themeName)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(themeName);

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(new UltimateUpdater.Services.Cleanup.CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);
            foreach (var group in viewModel.Groups)
                group.IsExpanded = true;

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"cleanup-not-automatic-{language}-{themeName}", (int)window.MinWidth, 1600);

            var markers = FindAllByName<FrameworkElement>(content, "NotAutomaticMarker")
                .Where(m => m.Visibility == Visibility.Visible && m.ActualWidth > 0).ToList();
            Assert.NotEmpty(markers);

            var card = FindByName<FrameworkElement>(content, "CleanupTargetsCard")!;
            var checkedRows = 0;
            foreach (var marker in markers)
            {
                var item = (CleanupItemViewModel)marker.DataContext;
                Assert.True(item.NotAutomatic, $"{item.Target.Id} carries the marker but is not manual only");

                // The row's own title: the nearest ancestor that holds an ItemTitle.
                DependencyObject? ancestor = marker;
                TextBlock? title = null;
                while (ancestor is not null && title is null)
                {
                    ancestor = VisualTreeHelper.GetParent(ancestor);
                    if (ancestor is FrameworkElement scope)
                        title = FindByName<TextBlock>(scope, "ItemTitle");
                }

                Assert.NotNull(title);
                var markerCentre = BoundsIn(content, marker);
                var titleBounds = BoundsIn(content, title!);
                var delta = Math.Abs((markerCentre.Top + markerCentre.Height / 2) - (titleBounds.Top + titleBounds.Height / 2));
                Assert.True(delta <= 1, $"{item.Target.Id}: marker centre is {delta:F1} px off the title centre");
                Assert.True(markerCentre.Left >= titleBounds.Right - 0.5, $"{item.Target.Id}: the marker {markerCentre} must sit right of the title {titleBounds}");
                // The card scrolls its rows, so only the horizontal extent is a fixed bound.
                var cardBounds = BoundsIn(content, card);
                Assert.True(markerCentre.Left >= cardBounds.Left && markerCentre.Right <= cardBounds.Right, $"{item.Target.Id}: the marker {markerCentre} leaves the card {cardBounds}");
                checkedRows++;
            }

            Assert.True(checkedRows > 0);

            // A row the rule allows carries no visible marker.
            foreach (var hidden in FindAllByName<FrameworkElement>(content, "NotAutomaticMarker")
                         .Where(m => m.DataContext is CleanupItemViewModel { NotAutomatic: false }))
                Assert.NotEqual(Visibility.Visible, hidden.Visibility);
        });

        AssertRendered(result);
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using UltimateUpdater.Views.Cleanup;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The profile picker (label, box, and the save button that only shows after a hand-made change) shares the
    /// toolbar row with the legend at the window's minimum width, in the longest language: nothing clipped, nothing overlapping.
    /// </summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Cleanup_profile_picker_and_save_button_fit_in_german(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(
                new UltimateUpdater.Services.Cleanup.CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            // A saved profile with the longest realistic name, then a change on top of it: the save button shows.
            viewModel.Items.First(i => i.IsSelected).IsSelected = false;
            viewModel.SaveSelectionAs("Wöchentliche Reinigung");
            viewModel.Items.Last(i => i.IsSelected).IsSelected = false;
            Assert.True(viewModel.IsSelectionModified);

            var window = new CleanupWindow(viewModel) { DisplayPercent = 42 };
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"cleanup-profile-picker-{language}", (int)window.MinWidth, 700);

            var toolbar = FindByName<FrameworkElement>(content, "CleanupToolbarRow")!;
            var toolbarBounds = BoundsIn(content, toolbar);
            var legend = FindByName<FrameworkElement>(content, "CleanupLegend")!;

            var rects = new List<(string Name, Rect Bounds)>();
            foreach (var name in new[] { "CleanupProfileLabel", "CleanupProfileBox", "CleanupSelectMenuButton", "CleanupProfileSaveButton" })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.ActualWidth > 0, $"{name} must be on screen");
                Assert.True(element.ActualWidth + element.Margin.Left + element.Margin.Right >= element.DesiredSize.Width - 0.5,
                    $"{name} is clipped: {element.ActualWidth:F1} of {element.DesiredSize.Width:F1}");
                var bounds = BoundsIn(content, element);
                Assert.True(toolbarBounds.Contains(bounds), $"{name} {bounds} leaves the toolbar row {toolbarBounds}");
                rects.Add((name, bounds));
            }

            for (var i = 0; i < rects.Count; i++)
            {
                for (var j = i + 1; j < rects.Count; j++)
                    Assert.False(rects[i].Bounds.IntersectsWith(rects[j].Bounds), $"{rects[i].Name} {rects[i].Bounds} overlaps {rects[j].Name} {rects[j].Bounds}; toolbar {toolbarBounds}, legend {BoundsIn(content, legend)}");
            }

            var legendBounds = BoundsIn(content, legend);
            Assert.True(rects[^1].Bounds.Right <= legendBounds.Left, $"the save button {rects[^1].Bounds} runs into the legend {legendBounds}");

            // The box reads the chosen profile's name in full, not an ellipsis.
            var box = FindByName<ComboBox>(content, "CleanupProfileBox")!;
            Assert.Equal("Wöchentliche Reinigung", ((CleanupProfileOption)box.SelectedItem).Name);

            // No delete button in the closed box: the x only exists inside the dropdown's rows.
            var closedBoxDelete = FindByName<FrameworkElement>(box, "DeleteProfileButton");
            Assert.True(closedBoxDelete is null || closedBoxDelete.Visibility != Visibility.Visible, "the closed box must not show a delete button");
        });

        AssertRendered(result);
    }

    /// <summary>The profile picker offers no save button while the ticks still match the chosen profile.</summary>
    [Fact]
    public void Cleanup_profile_save_button_is_hidden_until_the_selection_changes()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("en");

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(
                new UltimateUpdater.Services.Cleanup.CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            var window = new CleanupWindow(viewModel) { DisplayPercent = 42 };
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "cleanup-profile-picker-unchanged", (int)window.MinWidth, 700);

            var save = FindByName<FrameworkElement>(content, "CleanupProfileSaveButton")!;
            Assert.NotEqual(Visibility.Visible, save.Visibility);
            var picker = FindByName<FrameworkElement>(content, "CleanupProfilePickerPanel")!;
            Assert.True(picker.Visibility == Visibility.Visible && picker.ActualWidth > 0, "the picker itself is on screen once the rows exist");
        });
    }

    /// <summary>The selection menu next to the picker: three entries, each wired to a command of the window's view model and named in the current language.</summary>
    [Fact]
    public void Cleanup_select_menu_entries_are_bound_to_the_view_model()
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply("de");

            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json"));
            var viewModel = new CleanupViewModel(
                new UltimateUpdater.Services.Cleanup.CleanupService(logging), logging, settings);
            WpfHarness.WaitForCleanupCatalog(viewModel);

            var window = new CleanupWindow(viewModel) { DisplayPercent = 0 };
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, "cleanup-select-menu", (int)window.MinWidth, 700);

            // The render detaches the content from the window; give it its view model again, as the window did.
            content.DataContext = viewModel;
            var button = FindByName<Wpf.Ui.Controls.DropDownButton>(content, "CleanupSelectMenuButton")!;
            var menu = Assert.IsType<ContextMenu>(button.Flyout);
            menu.PlacementTarget = button;

            var items = menu.Items.OfType<MenuItem>().ToList();
            Assert.Equal(3, items.Count);
            Assert.All(items, i =>
            {
                Assert.NotNull(i.Command);
                Assert.False(string.IsNullOrWhiteSpace(i.Header as string));
            });
            Assert.Equal(LocalizationService.Instance["CleanupSelectNone"], items[1].Header);
            Assert.Same(viewModel.SelectNoneCommand, items[1].Command);
            Assert.Same(viewModel.SelectAllExceptRiskyCommand, items[2].Command);
        });
    }

    /// <summary>The profile name dialog: prompt, field, both buttons, and an inline error for an empty name.</summary>
    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void Cleanup_profile_name_dialog_renders(string language)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("dark");

            var window = new CleanupProfileNameDialog(string.Empty);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"cleanup-profile-name-{language}", 440, 220);

            foreach (var name in new[] { "PromptLabel", "NameBox", "CancelButton", "SaveButton" })
            {
                var element = FindByName<FrameworkElement>(content, name);
                Assert.NotNull(element);
                Assert.True(element!.ActualWidth > 0 && element.ActualHeight > 0, $"{name} must be on screen");
                Assert.True(element.ActualWidth + element.Margin.Left + element.Margin.Right >= element.DesiredSize.Width - 0.5, $"{name} is clipped");
            }

            var nameBox = FindByName<TextBox>(content, "NameBox")!;
            Assert.Equal(40, nameBox.MaxLength);

            // Saving with an empty field says why instead of closing.
            var save = FindByName<Button>(content, "SaveButton")!;
            save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var error = FindByName<TextBlock>(content, "ErrorText")!;
            Assert.Equal(LocalizationService.Instance["CleanupProfileNameEmpty"], error.Text);

            // A built-in name is refused with its own message; typing clears the error again.
            nameBox.Text = LocalizationService.Instance["CleanupProfileThorough"];
            save.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Equal(LocalizationService.Instance["CleanupProfileNameReserved"], error.Text);

            nameBox.Text = "Weekly";
            Assert.Equal(string.Empty, error.Text);
        });

        AssertRendered(result);
    }

    private static Rect BoundsIn(FrameworkElement ancestor, FrameworkElement element) =>
        new(element.TransformToAncestor(ancestor).Transform(new Point(0, 0)), new Size(element.ActualWidth, element.ActualHeight));
}

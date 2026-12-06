using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("it")]
    [InlineData("ja")]
    [InlineData("nl")]
    [InlineData("pl")]
    [InlineData("pt")]
    [InlineData("ro")]
    [InlineData("tr")]
    [InlineData("zh-Hans")]
    public void Tutorial_card_fits_in_every_language(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            viewModel.ShowFirstRunTutorial();
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"tutorial-{language}", 1000, 900);
            var card = FindByName<Border>(content, "TutorialCard");
            Assert.NotNull(card);
            Assert.Equal(Visibility.Visible, card!.Visibility);
            for (var i = 1; i <= 4; i++)
            {
                var text = FindByName<TextBlock>(content, $"TutorialStep{i}Text");
                Assert.NotNull(text);
                Assert.True(text!.ActualWidth > 0 && text.ActualHeight > 0);
                // DesiredSize includes the margin (step 1 has a top margin), ActualHeight does not.
                var margin = text.Margin;
                text.Measure(new Size(text.ActualWidth + margin.Left + margin.Right, double.PositiveInfinity));
                Assert.True(text.DesiredSize.Height - margin.Top - margin.Bottom <= text.ActualHeight + 1, $"Clipped: {language} step {i}");
                AssertNoChildClips(card, [text]);
            }
        });
    }
    [Fact]
    public void Dismiss_saves_and_hides()
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, _, settings) = CreateMainViewModel("en");
            Assert.False(viewModel.ShowTutorial);
            viewModel.ShowFirstRunTutorial();
            Assert.True(viewModel.ShowTutorial);
            viewModel.DismissTutorialCommand.Execute(null);
            settings.Flush();
            Assert.False(viewModel.ShowTutorial);
            var path = (string)typeof(SettingsService).GetField("_settingsPath", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(settings)!;
            Assert.True(new SettingsService(new LoggingService(), path).Current.Ui.TutorialDone);
        });
    }

}

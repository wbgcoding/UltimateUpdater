using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Self_update_offer_card_fits(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            settings.Current.Ui.TutorialDone = true;
            viewModel.ShowFirstRunTutorial();
            Assert.True(viewModel.ShowSelfUpdateOffer);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"selfupdate-offer-{language}", 1000, 900);

            var card = FindByName<Border>(content, "SelfUpdateOfferCard");
            Assert.NotNull(card);
            Assert.Equal(Visibility.Visible, card!.Visibility);
            Assert.True(card.ActualWidth > 0 && card.ActualHeight > 0);

            var text = FindByName<TextBlock>(content, "SelfUpdateOfferTextBlock");
            Assert.NotNull(text);
            text!.Measure(new Size(text.ActualWidth, double.PositiveInfinity));
            Assert.True(text.DesiredSize.Height <= text.ActualHeight + 1, $"Clipped: {language}");
            AssertNoChildClips(card, [text]);

            // The tour is not shown next to it.
            Assert.False(viewModel.ShowTutorial);
        });
    }
}

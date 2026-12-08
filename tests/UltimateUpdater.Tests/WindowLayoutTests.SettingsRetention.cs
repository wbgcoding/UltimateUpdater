using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The Data section keeps logs and history behind one "Keep for" choice; the separate choices and the
    /// registry backup count sit in a collapsed expander below it. Collapsed it shows only its header,
    /// expanded it shows all three combos, every one inside the card, in both languages and both sizes.
    /// </summary>
    [Theory]
    [InlineData("en", 800, false)]
    [InlineData("en", 604, false)]
    [InlineData("en", 800, true)]
    [InlineData("en", 604, true)]
    [InlineData("de", 800, false)]
    [InlineData("de", 604, false)]
    [InlineData("de", 800, true)]
    [InlineData("de", 604, true)]
    public void Settings_keep_for_card_renders_collapsed_and_expanded(string language, int width, bool expanded)
    {
        WpfHarness.OnUiThread(() =>
        {
            FrameworkElement root;
            SettingsWindow window;
            if (language == "de")
            {
                (window, root) = SettingsWindowForCards();
                ((Expander)window.FindName("RetentionDetailsExpander")!).IsExpanded = expanded;
                AssertRendered(WpfHarness.RenderWindow(window, $"settings-keep-for-de-{width}-{expanded}", width, 4000));
            }
            else
            {
                (window, var scroll, _) = LayOutSettingsWindow(width);
                ((Expander)window.FindName("RetentionDetailsExpander")!).IsExpanded = expanded;
                root = (FrameworkElement)scroll.Content;
                root.UpdateLayout();
            }

            var keepFor = (ComboBox)window.FindName("KeepForRetentionCombo")!;
            var expander = (Expander)window.FindName("RetentionDetailsExpander")!;
            var card = AncestorOf<Border>(keepFor, b => IsKeyedStyle(window, b, "Card"))!;
            Assert.True(keepFor.ActualWidth > 0 && keepFor.ActualHeight > 0, "the Keep for combo was not laid out");
            Assert.Equal(expanded, expander.IsExpanded);

            double Right(FrameworkElement e) => e.TransformToAncestor(card).Transform(new Point(e.ActualWidth, 0)).X;
            Assert.True(Right(keepFor) <= card.ActualWidth + 0.5, "the Keep for combo sticks out of its card");

            if (!expanded)
            {
                Assert.True(expander.ActualHeight < 80, $"the collapsed expander is {expander.ActualHeight:0} px tall");
                return;
            }

            foreach (var name in new[] { "LogRetentionCombo", "HistoryRetentionCombo", "CleanupRetentionCombo" })
            {
                var combo = (ComboBox)window.FindName(name)!;
                Assert.True(combo.ActualWidth > 0, $"{name} was not laid out inside the expanded expander");
                Assert.True(Right(combo) <= card.ActualWidth + 0.5, $"{name} sticks out of its card");
                Assert.True(AncestorOf<Expander>(combo, _ => true) is not null, $"{name} is not inside the expander");
            }
        });
    }
}

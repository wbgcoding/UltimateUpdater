using System.Windows;
using System.Windows.Controls;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>The restart banner with the two remind links and the "I will remind you" note: nothing clipped in either language.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public void Reboot_notice_with_remind_links_fits(string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            var (viewModel, theme, settings) = CreateMainViewModel(language);
            viewModel.ShowRebootNotice(3);
            viewModel.RemindRebootInEveningCommand.Execute(null);
            var window = new MainWindow(viewModel, theme, settings);
            var content = (FrameworkElement)window.Content;
            WpfHarness.RenderWindow(window, $"reboot-notice-remind-{language}", 1000, 900);

            var card = FindByName<Border>(content, "RebootNoticeCard");
            Assert.NotNull(card);
            Assert.Equal(Visibility.Visible, card!.Visibility);
            Assert.True(card.ActualWidth > 0 && card.ActualHeight > 0);
            Assert.True(viewModel.HasRebootReminderNote);
        });
    }

    /// <summary>The restart question with its three answers (restart now, in 1 hour, this evening): all three buttons readable in German, the longest copy.</summary>
    [Fact]
    public void Reboot_question_with_three_answers_renders()
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            ApplyTheme("dark");

            var viewModel = new MessageDialogViewModel(
                DialogKind.Warning, "Neustart erforderlich", "Für eine Aktualisierung ist ein Neustart nötig.",
                "Git" + Environment.NewLine + "Node.js", "Jetzt neu starten", "In 1 Stunde erinnern",
                tertiaryText: "Heute Abend erinnern");
            var window = new MessageDialogWindow(viewModel);
            result = WpfHarness.RenderWindow(window, "message-dialog-reboot-three-de", (int)window.MinWidth, 320);
        });

        AssertRendered(result);
    }
}

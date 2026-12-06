using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Help;
using UltimateUpdater.Views.Uninstall;
using Xunit;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The "?" sits in the title bar of the main, cleanup and uninstaller windows, left of minimize and not on top of it,
    /// carries the localized name a screen reader and the tooltip read, and each window answers F1.
    /// </summary>
    [Theory]
    [InlineData("main", "en")]
    [InlineData("main", "de")]
    [InlineData("cleanup", "de")]
    [InlineData("uninstaller", "en")]
    public void Title_bar_shows_help_left_of_minimize(string which, string language)
    {
        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme("light");

            Window window;
            switch (which)
            {
                case "main":
                    var (viewModel, theme, settings) = CreateMainViewModel(language);
                    window = new MainWindow(viewModel, theme, settings);
                    break;
                case "cleanup":
                    var logging = new LoggingService();
                    var cleanup = new CleanupViewModel(new CleanupService(logging), logging, new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-test-settings-"), "settings.json")));
                    WpfHarness.WaitForCleanupCatalog(cleanup);
                    window = new CleanupWindow(cleanup) { DisplayPercent = 0 };
                    break;
                default:
                    window = new UninstallerWindow(CreateUninstallerViewModel());
                    break;
            }

            var f1 = window.InputBindings.OfType<KeyBinding>().Where(binding => binding.Key == Key.F1).ToList();
            Assert.True(f1.Count == 1 && f1[0].Command is not null, $"{which}: exactly one F1 binding with a command expected, found {f1.Count}.");

            var content = (DependencyObject)window.Content;
            WpfHarness.RenderWindow(window, $"titlebar-help-{which}-{language}", 1000, 700);

            var bar = FindAllDescendants<Wpf.Ui.Controls.TitleBar>(content).Single();
            Assert.True(bar.ShowHelp, $"{which}: the title bar does not ask for the help button.");

            var help = TitleBarHelp.FindHelpButton(bar);
            var minimize = bar.Template.FindName("PART_MinimizeButton", bar) as FrameworkElement;
            Assert.NotNull(help);
            Assert.NotNull(minimize);
            Assert.True(help!.ActualWidth > 0 && help.Visibility == Visibility.Visible, $"{which}: the help button is not visible.");

            var helpRight = help.TransformToAncestor(bar).Transform(new Point(help.ActualWidth, 0)).X;
            var minimizeLeft = minimize!.TransformToAncestor(bar).Transform(new Point(0, 0)).X;
            Assert.True(helpRight <= minimizeLeft + 0.5, $"{which}: the help button ends at {helpRight}, past the minimize button at {minimizeLeft}.");

            var expected = LocalizationService.Instance["HelpButtonTooltip"];
            Assert.Equal(expected, AutomationProperties.GetName(help));
            Assert.Equal(expected, help.ToolTip);
            Assert.Contains("F1", expected);

            // A closed MainWindow runs the real shutdown path and takes the shared application down for the next test.
            if (which != "main")
                window.Close();
            ApplyTheme("dark");
            LocalizationService.Instance.Apply("de");
        });
    }
}

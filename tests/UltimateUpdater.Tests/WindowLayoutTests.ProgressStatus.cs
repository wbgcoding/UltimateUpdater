using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.ViewModels.Uninstall;
using UltimateUpdater.Views.Uninstall;

namespace UltimateUpdater.Tests;

public partial class WindowLayoutTests
{
    /// <summary>
    /// The state word of a progress row ("Wartet", "Fehlgeschlagen", "Entfernt, Neustart nötig") sits at the list's right
    /// edge: at the smallest window, in both languages, it is laid out in the width it asks for (or wraps) and ends
    /// inside the list's viewport, so the scrollbar and the border never cut it.
    /// </summary>
    [Theory]
    [InlineData("de", "dark")]
    [InlineData("de", "light")]
    [InlineData("en", "dark")]
    [InlineData("en", "light")]
    [Trait("Layer", "UI")]
    public void Uninstall_progress_rows_keep_the_state_text_inside_the_list_at_the_minimum_size(string language, string theme)
    {
        RenderResult? result = null;

        WpfHarness.OnUiThread(() =>
        {
            LocalizationService.Instance.Apply(language);
            ApplyTheme(theme);

            var owner = CreateUninstallerViewModel();
            var rows = owner.AllRows.Where(row => row.Selectable && !row.IsRisky).Take(5).ToList();
            rows[0].State = UninstallRowState.Removed;
            rows[1].State = UninstallRowState.Failed;
            rows[1].Reason = "Das Programm hat den Fehlercode 1603 gemeldet.";
            rows[1].ResultDetail = "Error 1603: a fatal error occurred during installation.";
            rows[2].State = UninstallRowState.NeedsRestart;
            rows[3].State = UninstallRowState.NotStarted;
            rows[4].State = UninstallRowState.Waiting;
            var progress = new UninstallProgressViewModel(owner, rows);

            var window = new UninstallProgressWindow(progress);
            var content = (FrameworkElement)window.Content;
            result = WpfHarness.RenderWindow(window, $"uninstall-progress-state-{theme}-{language}", (int)window.MinWidth, (int)window.MinHeight);

            var viewer = FindFirstDescendant<ScrollViewer>(FindByName<FrameworkElement>(content, "ListCard")!)!;
            // The list's scrollbar floats over the right edge of the viewport: the text must stay clear of it, not touch it.
            var bar = FindAllByName<System.Windows.Controls.Primitives.ScrollBar>(content, "PART_VerticalScrollBar").First(candidate => candidate.ActualWidth > 0);
            var limit = viewer.ViewportWidth - bar.ActualWidth - 6;
            var viewerOrigin = viewer.TransformToAncestor(content).Transform(new Point(0, 0));
            var states = FindAllByName<TextBlock>(content, "ProgressStateLine").Where(line => line.ActualWidth > 0).ToList();
            Assert.True(states.Count >= 4, "the state texts were not rendered, so nothing was measured");

            foreach (var line in states)
            {
                var origin = line.TransformToAncestor(content).Transform(new Point(0, 0));
                var right = origin.X + line.ActualWidth - viewerOrigin.X;
                Assert.True(right <= limit + 0.5, $"'{line.Text}' ends at {right:0} px, the free part of the list ends at {limit:0} px");

                // The text block got the width its unwrapped text asks for, or wrapped into more lines instead of being cut.
                line.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var unwrapped = line.DesiredSize.Width - line.Margin.Left - line.Margin.Right;
                Assert.True(line.ActualWidth + 0.5 >= unwrapped || line.ActualHeight > line.FontSize * 1.8,
                    $"'{line.Text}' is cut: it is {line.ActualWidth:0} px wide, its text needs {unwrapped:0} px");
            }

            progress.Dispose();
        });

        AssertRendered(result);
    }
}

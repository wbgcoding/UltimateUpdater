using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.ViewModels.Settings;
using UltimateUpdater.Views.Controls;
using Wpf.Ui.Appearance;

namespace UltimateUpdater.Tests;

/// <summary>The schedule editor shows exactly the parts its kind needs, with a name for every control.</summary>
[Collection(WpfRenderCollection.Name)]
[Trait("Layer", "UI")]
public class ScheduleEditorTests
{
    [Theory]
    [InlineData(ScheduleKind.Off, "KindCombo")]
    [InlineData(ScheduleKind.Interval, "KindCombo,IntervalCombo")]
    [InlineData(ScheduleKind.Daily, "KindCombo,AtWord,TimeBox")]
    [InlineData(ScheduleKind.Weekly, "KindCombo,OnWord,DayCombo,AtWord,TimeBox")]
    [InlineData(ScheduleKind.AtLogon, "KindCombo,LogonDelayCombo")]
    public void Each_kind_shows_only_its_own_parts(ScheduleKind kind, string visibleNames)
    {
        WpfHarness.OnUiThread(() =>
        {
            WpfHarness.ApplyTheme(ApplicationTheme.Light);
            LocalizationService.Instance.Apply("en");

            var model = new AutomationSchedule { Kind = kind };
            var editor = new ScheduleEditor { DataContext = new AutomationScheduleViewModel(model, () => { }) };
            var window = new Window { Content = editor, Width = 700, Height = 160 };
            _ = WpfHarness.RenderWindow(window, $"schedule-editor-{kind}", 700, 160);

            var expected = visibleNames.Split(',').ToHashSet();
            foreach (var name in new[] { "KindCombo", "IntervalCombo", "OnWord", "DayCombo", "AtWord", "TimeBox", "LogonDelayCombo" })
            {
                var element = (FrameworkElement)editor.FindName(name)!;
                if (expected.Contains(name))
                {
                    Assert.True(element.Visibility == Visibility.Visible && element.ActualWidth > 0, $"{kind}: {name} should be shown.");
                    Assert.False(string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(element))
                        && element is not TextBlock, $"{kind}: {name} has no accessible name.");
                }
                else
                {
                    Assert.True(element.Visibility != Visibility.Visible, $"{kind}: {name} should be hidden.");
                }
            }

            var status = (TextBlock)editor.FindName("StatusLine")!;
            Assert.Equal(kind == ScheduleKind.Off ? string.Empty : ((AutomationScheduleViewModel)editor.DataContext).StatusText, status.Text);
        });
    }

    [Fact]
    public void A_bad_time_shows_the_hint_and_a_good_one_clears_it()
    {
        WpfHarness.OnUiThread(() =>
        {
            WpfHarness.ApplyTheme(ApplicationTheme.Light);
            LocalizationService.Instance.Apply("en");

            var viewModel = new AutomationScheduleViewModel(new AutomationSchedule { Kind = ScheduleKind.Daily }, () => { });
            var editor = new ScheduleEditor { DataContext = viewModel };
            var window = new Window { Content = editor, Width = 700, Height = 160 };
            _ = WpfHarness.RenderWindow(window, "schedule-editor-bad-time", 700, 160);

            viewModel.TimeText = "99:99";
            Settle(editor);
            var error = (TextBlock)editor.FindName("TimeError")!;
            Assert.Equal(Visibility.Visible, error.Visibility);
            Assert.Equal("Enter a time like 08:30.", error.Text);

            viewModel.TimeText = "7:30";
            Settle(editor);
            Assert.NotEqual(Visibility.Visible, error.Visibility);
            Assert.Equal("07:30", ((TextBox)editor.FindName("TimeBox")!).Text);
        });
    }

    /// <summary>Lets the pending binding updates run and lays the editor out again (it stays in the host the first render put it in).</summary>
    private static void Settle(FrameworkElement editor)
    {
        editor.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.SystemIdle);
        editor.UpdateLayout();
    }
}

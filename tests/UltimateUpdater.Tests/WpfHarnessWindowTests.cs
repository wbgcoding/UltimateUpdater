using System.Windows;

namespace UltimateUpdater.Tests;

/// <summary>Guards what the test harness puts on the desktop: nothing a person at the machine can see.</summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class WpfHarnessWindowTests
{
    [Fact]
    public void The_placeholder_main_window_sits_off_screen_and_never_takes_focus()
    {
        WpfHarness.OnUiThread(() =>
        {
            var window = Application.Current!.MainWindow;

            Assert.NotNull(window);
            Assert.True(window!.Left <= -32000, $"The placeholder window sits at Left={window.Left}, so it can flash on the desktop.");
            Assert.True(window.Top <= -32000, $"The placeholder window sits at Top={window.Top}, so it can flash on the desktop.");
            Assert.False(window.ShowActivated);
        });
    }
}

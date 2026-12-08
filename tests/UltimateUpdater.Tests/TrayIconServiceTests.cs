using System.Windows.Forms;

namespace UltimateUpdater.Tests;

/// <summary>The tray icon's clicks: a left click opens the window, a right click opens the menu, nothing else reacts.</summary>
[Collection("UiLanguage")]
public sealed class TrayIconServiceTests
{
    [Fact]
    public void Left_click_raises_open()
    {
        using var tray = new TrayIconService(new LoggingService());
        var opened = 0;
        tray.OpenRequested += () => opened++;

        tray.HandleMouseUp(MouseButtons.Left);

        Assert.Equal(1, opened);
    }

    [Theory]
    [InlineData(MouseButtons.Middle)]
    [InlineData(MouseButtons.XButton1)]
    [InlineData(MouseButtons.None)]
    public void Other_buttons_do_not_open_the_window(MouseButtons button)
    {
        using var tray = new TrayIconService(new LoggingService());
        var opened = 0;
        tray.OpenRequested += () => opened++;

        tray.HandleMouseUp(button);

        Assert.Equal(0, opened);
    }
}

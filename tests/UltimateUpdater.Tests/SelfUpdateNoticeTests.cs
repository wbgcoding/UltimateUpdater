using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

/// <summary>A tray user hears about a new app version once, and only while the window is hidden.</summary>
[Collection("UiLanguage")]
public sealed class SelfUpdateNoticeTests : IDisposable
{
    private readonly string _dir = TestTempRun.Create("wu-selfupdate-notice-");
    private readonly List<(string Title, string Message)> _raised = [];
    private readonly NotificationService _service;
    private readonly SettingsService _settings;

    public SelfUpdateNoticeTests()
    {
        LocalizationService.Instance.Apply("en");
        _settings = new SettingsService(new LoggingService(), Path.Combine(_dir, "settings.json"));
        _service = new NotificationService(_settings, new LoggingService()) { RaiseWithoutApplicationForTest = true };
        _service.NotificationRequested += (title, message) => _raised.Add((title, message));
    }

    public void Dispose()
    {
        QuietMode.OverrideForTest = null;
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    // Set per call: an async-local value set in the constructor need not reach the test method.
    private void Notify(string version, bool windowVisible)
    {
        QuietMode.OverrideForTest = () => false;
        _service.NotifySelfUpdateAvailable(version, windowVisible);
    }

    [Fact]
    public void Notice_once_per_version()
    {
        Notify("1.3.0", windowVisible: false);
        Notify("1.3.0", windowVisible: false);

        var notice = Assert.Single(_raised);
        Assert.Equal("New version of Ultimate Updater", notice.Title);
        Assert.Equal("Version 1.3.0 is ready. Open the app to install it.", notice.Message);
        Assert.Equal("1.3.0", _settings.Current.SelfUpdate.LastNotifiedVersion);

        Notify("1.3.1", windowVisible: false);

        Assert.Equal(2, _raised.Count);
        Assert.Equal("1.3.1", _settings.Current.SelfUpdate.LastNotifiedVersion);
    }

    [Fact]
    public void No_notice_while_the_window_is_visible()
    {
        Notify("1.3.0", windowVisible: true);

        Assert.Empty(_raised);
        Assert.Null(_settings.Current.SelfUpdate.LastNotifiedVersion);

        // The same version still gets its balloon once the window is hidden to the tray.
        Notify("1.3.0", windowVisible: false);

        Assert.Single(_raised);
    }

    [Fact]
    public void No_notice_when_update_messages_are_switched_off()
    {
        _settings.Current.Notify.OnFound = false;

        Notify("1.3.0", windowVisible: false);

        Assert.Empty(_raised);
    }

    [Fact]
    public void A_notice_waits_while_the_user_is_busy()
    {
        QuietMode.OverrideForTest = () => true;
        _service.NotifySelfUpdateAvailable("1.3.0", mainWindowVisible: false);

        Assert.Empty(_raised);
        Assert.Equal(1, _service.HeldCount);

        QuietMode.OverrideForTest = () => false;
        _service.FlushHeld();

        Assert.Single(_raised);
    }

    [Fact]
    public void A_factory_reset_forgets_the_announced_version()
    {
        Notify("1.3.0", windowVisible: false);

        _settings.Reset();

        Assert.Null(_settings.Current.SelfUpdate.LastNotifiedVersion);
    }
}

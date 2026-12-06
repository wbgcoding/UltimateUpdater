using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

/// <summary>While the user is busy (full-screen game, presentation, do not disturb) messages wait: at most five,
/// the newest, none older than six hours; the setting switches the holding off.</summary>
[Collection("UiLanguage")]
public sealed class QuietModeTests : IDisposable
{
    private readonly string _dir = TestTempRun.Create("wu-quiet-mode-");
    private readonly List<string> _raised = [];
    private readonly NotificationService _service;
    private readonly SettingsService _settings;

    public QuietModeTests()
    {
        _settings = new SettingsService(new LoggingService(), Path.Combine(_dir, "settings.json"));
        _service = new NotificationService(_settings, new LoggingService()) { RaiseWithoutApplicationForTest = true };
        _service.NotificationRequested += (_, message) => _raised.Add(message);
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

    [Fact]
    public void A_message_while_the_user_is_busy_is_held_and_shown_once_they_are_not()
    {
        QuietMode.OverrideForTest = () => true;

        _service.NotifyRebootNeeded(2);

        Assert.Empty(_raised);
        Assert.Equal(1, _service.HeldCount);

        _service.FlushHeld();
        Assert.Empty(_raised);

        QuietMode.OverrideForTest = () => false;
        _service.FlushHeld();

        Assert.Single(_raised);
        Assert.Equal(0, _service.HeldCount);
    }

    [Fact]
    public void A_message_while_the_user_is_not_busy_is_shown_at_once()
    {
        QuietMode.OverrideForTest = () => false;

        _service.NotifyRebootNeeded(1);

        Assert.Single(_raised);
        Assert.Equal(0, _service.HeldCount);
    }

    [Fact]
    public void With_the_setting_off_nothing_is_held_even_when_the_user_is_busy()
    {
        QuietMode.OverrideForTest = () => true;
        _settings.Current.Automation.Conditions.QuietWhileBusy = false;

        _service.NotifyRebootNeeded(1);

        Assert.Single(_raised);
    }

    [Fact]
    public void Only_the_newest_five_messages_are_kept()
    {
        QuietMode.OverrideForTest = () => true;
        for (var count = 1; count <= 7; count++)
            _service.NotifyRebootNeeded(count);

        Assert.Equal(NotificationService.MaxHeld, _service.HeldCount);

        QuietMode.OverrideForTest = () => false;
        _service.FlushHeld();

        Assert.Equal(NotificationService.MaxHeld, _raised.Count);
    }

    [Fact]
    public void A_message_older_than_six_hours_is_dropped_instead_of_shown()
    {
        QuietMode.OverrideForTest = () => true;
        _service.NotifyRebootNeeded(1);

        QuietMode.OverrideForTest = () => false;
        _service.FlushHeld(DateTimeOffset.Now + NotificationService.MaxHeldAge + TimeSpan.FromMinutes(1));

        Assert.Empty(_raised);
        Assert.Equal(0, _service.HeldCount);
    }

    [Fact]
    public void The_shell_query_answers_without_throwing()
    {
        QuietMode.OverrideForTest = null;

        _ = QuietMode.IsUserBusy();
    }
}

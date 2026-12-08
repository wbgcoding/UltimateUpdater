using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

/// <summary>The balloon at the end of a run: the counts, and the failed part only when something failed.</summary>
[Collection("UiLanguage")]
public sealed class NotificationServiceRunFinishedTests : IDisposable
{
    private readonly string _dir = TestTempRun.Create("wu-notify-run-");
    private readonly List<(string Title, string Message)> _raised = [];
    private readonly NotificationService _service;

    public NotificationServiceRunFinishedTests()
    {
        LocalizationService.Instance.Apply("en");
        var logging = new LoggingService();
        var settings = new SettingsService(logging, Path.Combine(_dir, "settings.json"));
        var state = new AutomationStateStore(logging, Path.Combine(_dir, "automation-state.json"));
        _service = new NotificationService(settings, logging, state) { RaiseWithoutApplicationForTest = true };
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

    [Fact]
    public void Failures_use_the_failed_text()
    {
        // Set per call: an async-local value set in the constructor need not reach the test method.
        QuietMode.OverrideForTest = () => false;
        _service.NotifyRunFinished(7, 1);

        var notice = Assert.Single(_raised);
        Assert.Equal("Updates finished", notice.Title);
        Assert.Equal("7 updated, 1 failed", notice.Message);
    }

    [Fact]
    public void A_clean_run_says_only_how_many_were_updated()
    {
        // Set per call: an async-local value set in the constructor need not reach the test method.
        QuietMode.OverrideForTest = () => false;
        _service.NotifyRunFinished(3, 0);

        Assert.Equal("3 updated", Assert.Single(_raised).Message);
    }
}

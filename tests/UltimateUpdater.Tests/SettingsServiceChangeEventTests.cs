namespace UltimateUpdater.Tests;

/// <summary>The two notifications the background task sync listens to.</summary>
public sealed class SettingsServiceChangeEventTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("wu-settings-events-").FullName;

    [Fact]
    public void A_deferred_save_and_a_reset_raise_their_events()
    {
        var service = new SettingsService(new LoggingService(), Path.Combine(_tempDir, "settings.json"));
        var saves = 0;
        var resets = 0;
        service.SaveRequested += () => saves++;
        service.WasReset += () => resets++;

        service.SaveDeferred();
        service.Reset();

        Assert.Equal(1, saves);
        Assert.Equal(1, resets);
        service.Flush();
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
            // a late timer write may still hold the folder; the system temp sweep takes it
        }
    }
}

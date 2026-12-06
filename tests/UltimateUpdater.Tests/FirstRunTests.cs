namespace UltimateUpdater.Tests;

public class FirstRunTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("first-run-").FullName;
    private string SettingsPath => Path.Combine(_directory, "settings.json");

    [Fact]
    public void New_install_shows_the_tour()
    {
        var settings = new SettingsService(new LoggingService(), SettingsPath);
        Assert.False(settings.Current.Ui.TutorialDone);
    }

    [Fact]
    public void Existing_settings_file_skips_the_tour()
    {
        File.WriteAllText(SettingsPath, "{\"schemaVersion\":2}");
        var settings = new SettingsService(new LoggingService(), SettingsPath);
        Assert.True(settings.Current.Ui.TutorialDone);
    }

    [Fact]
    public void Factory_reset_keeps_the_tour_dismissed()
    {
        var settings = new SettingsService(new LoggingService(), SettingsPath);
        settings.Current.Ui.TutorialDone = true;
        settings.Reset();
        settings.Save();
        Assert.True(new SettingsService(new LoggingService(), SettingsPath).Current.Ui.TutorialDone);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}

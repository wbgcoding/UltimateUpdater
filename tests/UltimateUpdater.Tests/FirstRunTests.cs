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

    [Fact]
    public void Existing_user_with_the_check_on_has_answered_the_offer()
    {
        File.WriteAllText(SettingsPath, "{\"schemaVersion\":2,\"selfUpdate\":{\"enabled\":true}}");
        var settings = new SettingsService(new LoggingService(), SettingsPath);
        Assert.True(settings.Current.SelfUpdate.OfferAnswered);
    }

    [Fact]
    public void Existing_user_with_the_check_off_is_still_offered_it_once()
    {
        File.WriteAllText(SettingsPath, "{\"schemaVersion\":2,\"selfUpdate\":{\"enabled\":false}}");
        var settings = new SettingsService(new LoggingService(), SettingsPath);
        Assert.False(settings.Current.SelfUpdate.OfferAnswered);
        Assert.False(settings.Current.SelfUpdate.Enabled);
    }

    [Fact]
    public void Factory_reset_asks_the_offer_again()
    {
        var settings = new SettingsService(new LoggingService(), SettingsPath);
        settings.Current.SelfUpdate.OfferAnswered = true;
        settings.Reset();
        Assert.False(settings.Current.SelfUpdate.OfferAnswered);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}

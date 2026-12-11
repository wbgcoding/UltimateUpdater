using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Tests;

public partial class SettingsServiceTests
{
    [Fact]
    public void Fresh_settings_scan_downloads()
    {
        var service = new SettingsService(_logging, SettingsPath);

        Assert.True(service.Current.Security.ScanDownloads);
        Assert.True(new AppSettings().Security.ScanDownloads);
    }

    [Fact]
    public void Schema_2_file_gets_scan_downloads_on_once()
    {
        File.WriteAllText(SettingsPath, """{ "schemaVersion": 2, "security": { "scanDownloads": false } }""");

        var service = new SettingsService(_logging, SettingsPath);

        Assert.True(service.Current.Security.ScanDownloads);
        Assert.Equal(AppSettings.CurrentSchemaVersion, service.Current.SchemaVersion);
    }

    [Fact]
    public void Schema_3_file_keeps_an_explicit_off()
    {
        File.WriteAllText(SettingsPath, """{ "schemaVersion": 3, "security": { "scanDownloads": false } }""");

        var service = new SettingsService(_logging, SettingsPath);

        Assert.False(service.Current.Security.ScanDownloads);
    }

    [Fact]
    public void A_file_of_a_newer_schema_keeps_its_version_through_a_save_and_runs_no_migration()
    {
        File.WriteAllText(SettingsPath, """{ "schemaVersion": 99, "security": { "scanDownloads": false } }""");

        var service = new SettingsService(_logging, SettingsPath);
        service.Save();
        var reloaded = new SettingsService(_logging, SettingsPath);

        Assert.Equal(99, service.Current.SchemaVersion);
        Assert.Equal(99, reloaded.Current.SchemaVersion);
        Assert.False(reloaded.Current.Security.ScanDownloads);
    }

    [Fact]
    public void Reset_turns_scan_downloads_back_on()
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.Security.ScanDownloads = false;

        service.Reset();

        Assert.True(service.Current.Security.ScanDownloads);
    }
}

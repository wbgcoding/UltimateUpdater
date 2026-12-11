using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Tests;

public partial class SettingsServiceTests
{
    [Fact]
    public void Row_ages_are_empty_on_a_fresh_install_and_a_reset_clears_them()
    {
        var service = new SettingsService(_logging, SettingsPath);
        Assert.Empty(service.Current.CleanupMinFileAgeHours);

        service.Current.CleanupMinFileAgeHours["user-temp"] = 48;
        service.Reset();

        Assert.Empty(service.Current.CleanupMinFileAgeHours);
    }

    [Fact]
    public void Row_ages_loaded_from_a_hand_edited_file_are_repaired()
    {
        File.WriteAllText(SettingsPath, """{ "cleanupMinFileAgeHours": { "user-temp": -4, "thumbnail-cache": 99999, "": 5 } }""");

        var service = new SettingsService(_logging, SettingsPath);

        Assert.Equal(0, service.Current.CleanupMinFileAgeHours["user-temp"]);
        Assert.Equal(720, service.Current.CleanupMinFileAgeHours["thumbnail-cache"]);
        Assert.DoesNotContain("", service.Current.CleanupMinFileAgeHours.Keys);
    }

    [Fact]
    public void A_null_row_age_table_is_repaired()
    {
        File.WriteAllText(SettingsPath, """{ "cleanupMinFileAgeHours": null }""");

        var service = new SettingsService(_logging, SettingsPath);

        Assert.NotNull(service.Current.CleanupMinFileAgeHours);
    }
}

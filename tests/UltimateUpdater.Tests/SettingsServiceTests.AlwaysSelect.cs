namespace UltimateUpdater.Tests;

public partial class SettingsServiceTests
{
    [Fact]
    public void The_always_tick_list_survives_a_restart_without_blanks_or_duplicates()
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.AlwaysSelect.AddRange(["winget:Git.Git", " ", "winget:Git.Git", "npm:eslint", ""]);
        service.Save();

        var reloaded = new SettingsService(_logging, SettingsPath);

        Assert.Equal(["winget:Git.Git", "npm:eslint"], reloaded.Current.AlwaysSelect);
    }

    [Fact]
    public void Reset_empties_the_always_tick_list()
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.AlwaysSelect.Add("npm:eslint");

        service.Reset();

        Assert.Empty(service.Current.AlwaysSelect);
    }
}

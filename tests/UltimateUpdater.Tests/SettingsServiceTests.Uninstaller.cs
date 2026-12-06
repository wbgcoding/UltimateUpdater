using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

public partial class SettingsServiceTests
{
    [Fact]
    public void A_factory_reset_clears_the_uninstaller_filter()
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.UninstallerFilterRisks = [nameof(CleanupRiskLevel.Risky)];
        service.Current.UninstallerFilterKinds = [nameof(UninstallEntryKind.StoreApp)];
        service.Current.UninstallerFilterLast30Days = true;
        service.Current.UninstallerFilterMinMegabytes = 500;
        service.Current.UninstallerShowSystemEntries = true;
        service.Current.UninstallerSuggestionSensitivity = "Eager";
        service.Save();

        var reloaded = new SettingsService(_logging, SettingsPath);
        reloaded.Reset();
        reloaded.Save();

        var reset = new SettingsService(_logging, SettingsPath).Current;
        Assert.Empty(reset.UninstallerFilterRisks);
        Assert.Empty(reset.UninstallerFilterKinds);
        Assert.False(reset.UninstallerFilterLast30Days);
        Assert.Equal(0, reset.UninstallerFilterMinMegabytes);
        Assert.False(reset.UninstallerShowSystemEntries);
        Assert.Equal("Normal", reset.UninstallerSuggestionSensitivity);
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(1_000_001, 1_000_000)]
    public void Uninstaller_filter_settings_keep_only_known_enum_names_and_clamp_size(int savedSize, int expectedSize)
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.UninstallerFilterRisks = ["Risky", "Unknown", "Risky", "0"];
        service.Current.UninstallerFilterKinds = null!;
        service.Current.UninstallerFilterMinMegabytes = savedSize;
        service.Save();

        var reloaded = new SettingsService(_logging, SettingsPath).Current;
        Assert.Equal([nameof(CleanupRiskLevel.Risky)], reloaded.UninstallerFilterRisks);
        Assert.Empty(reloaded.UninstallerFilterKinds);
        Assert.Equal(expectedSize, reloaded.UninstallerFilterMinMegabytes);
    }

    [Fact]
    public void A_factory_reset_clears_the_uninstaller_window_size()
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.Ui.UninstallerWindowPlacement = new WindowPlacement { Width = 1040, Height = 640 };
        service.Save();

        var reloaded = new SettingsService(_logging, SettingsPath);
        Assert.Equal(1040d, reloaded.Current.Ui.UninstallerWindowPlacement?.Width);
        Assert.Equal(640d, reloaded.Current.Ui.UninstallerWindowPlacement?.Height);

        reloaded.Reset();
        reloaded.Save();

        Assert.Null(reloaded.Current.Ui.UninstallerWindowPlacement);
        Assert.Null(new SettingsService(_logging, SettingsPath).Current.Ui.UninstallerWindowPlacement);
    }

    [Theory]
    [InlineData("Careful", "Careful")]
    [InlineData("Eager", "Eager")]
    [InlineData("eager", "Normal")]
    [InlineData("Bold", "Normal")]
    [InlineData(null, "Normal")]
    public void The_suggestion_sensitivity_falls_back_to_normal_for_unknown_text(string? saved, string expected)
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.UninstallerSuggestionSensitivity = saved!;
        service.Save();

        Assert.Equal(expected, new SettingsService(_logging, SettingsPath).Current.UninstallerSuggestionSensitivity);
    }
}

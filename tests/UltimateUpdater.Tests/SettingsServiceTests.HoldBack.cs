using UltimateUpdater.Services.Scan;
using UltimateUpdater.ViewModels.Settings;

namespace UltimateUpdater.Tests;

public partial class SettingsServiceTests
{
    [Fact]
    public void Reset_turns_hold_back_off()
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.Install.HoldBackDays = 7;
        service.Save();

        var reloaded = new SettingsService(_logging, SettingsPath);
        Assert.Equal(7, reloaded.Current.Install.HoldBackDays);

        reloaded.Reset();

        Assert.Equal(0, reloaded.Current.Install.HoldBackDays);
    }

    [Theory]
    [InlineData(-3, 0)]
    [InlineData(2, 1)]
    [InlineData(5, 3)]
    [InlineData(14, 14)]
    [InlineData(400, 14)]
    public void A_hand_edited_hold_back_snaps_to_an_offered_value(int stored, int expected)
    {
        var service = new SettingsService(_logging, SettingsPath);
        service.Current.Install.HoldBackDays = stored;
        service.Save();

        Assert.Equal(expected, new SettingsService(_logging, SettingsPath).Current.Install.HoldBackDays);
    }

    [Fact]
    public void The_hold_back_choice_in_the_settings_view_model_is_saved()
    {
        var service = new SettingsService(_logging, SettingsPath);
        var viewModel = new SettingsViewModel(service, _logging, new ThemeService(), new AutostartService(_logging));

        Assert.Equal(HoldBack.AllowedDays, viewModel.HoldBackOptions.Select(option => option.Days));

        viewModel.HoldBackDays = 3;

        Assert.Equal(3, service.Current.Install.HoldBackDays);
    }
}

public class HoldBackTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_release_inside_the_window_is_held_back_until_its_end()
    {
        var published = Now.AddDays(-2);

        Assert.True(HoldBack.IsHeldBack(published, 7, Now));
        Assert.Equal(published.AddDays(7), HoldBack.Until(published, 7));
    }

    [Fact]
    public void A_release_older_than_the_window_is_not_held_back()
    {
        Assert.False(HoldBack.IsHeldBack(Now.AddDays(-8), 7, Now));
        Assert.False(HoldBack.IsHeldBack(Now.AddDays(-7), 7, Now));
    }

    [Fact]
    public void Off_or_an_unknown_date_holds_nothing()
    {
        Assert.False(HoldBack.IsHeldBack(Now, 0, Now));
        Assert.False(HoldBack.IsHeldBack(null, 14, Now));
        Assert.Null(HoldBack.Until(null, 14));
        Assert.Null(HoldBack.Until(Now, 0));
    }
}

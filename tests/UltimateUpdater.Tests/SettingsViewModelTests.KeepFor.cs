using UltimateUpdater.ViewModels.Settings;

namespace UltimateUpdater.Tests;

/// <summary>The combined "Keep logs and history for" choice.</summary>
public partial class SettingsViewModelTests
{
    [Fact]
    public void Keep_for_sets_logs_and_history()
    {
        var (viewModel, settings) = CreateWithSettings();
        Assert.Equal(30, viewModel.KeepForDays);

        viewModel.KeepForDays = 7;

        Assert.Equal(7, viewModel.LogRetentionDays);
        Assert.Equal(7, viewModel.HistoryRetentionDays);
        Assert.Equal(7, settings.Current.Logs.RetentionDays);
        Assert.Equal(7, settings.Current.HistoryRetentionDays);
        Assert.Equal(7, viewModel.KeepForChoice);
        Assert.DoesNotContain(viewModel.KeepForOptions, option => option.IsMixed);
    }

    [Fact]
    public void Different_values_show_mixed()
    {
        var (viewModel, _) = CreateWithSettings();
        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        viewModel.LogRetentionDays = 365;
        viewModel.HistoryRetentionDays = 3;

        Assert.Null(viewModel.KeepForDays);
        Assert.Equal(SettingsViewModel.DayOption.MixedDays, viewModel.KeepForChoice);
        Assert.True(viewModel.KeepForOptions[0].IsMixed);
        Assert.Equal(1, viewModel.KeepForOptions.Count(option => option.IsMixed));
        Assert.Contains(nameof(SettingsViewModel.KeepForChoice), changed);
        Assert.Equal([3, 7, 30, 365], viewModel.KeepForOptions.Where(option => !option.IsMixed).Select(option => option.Days));
    }

    [Fact]
    public void Picking_a_value_after_mixed_aligns_both()
    {
        var (viewModel, settings) = CreateWithSettings();
        viewModel.LogRetentionDays = 365;
        viewModel.HistoryRetentionDays = 3;
        Assert.Null(viewModel.KeepForDays);

        // Picking the display-only entry changes nothing.
        viewModel.KeepForChoice = SettingsViewModel.DayOption.MixedDays;
        Assert.Equal(365, viewModel.LogRetentionDays);
        Assert.Equal(3, viewModel.HistoryRetentionDays);

        viewModel.KeepForChoice = 30;

        Assert.Equal(30, viewModel.LogRetentionDays);
        Assert.Equal(30, viewModel.HistoryRetentionDays);
        Assert.Equal(30, settings.Current.Logs.RetentionDays);
        Assert.Equal(30, settings.Current.HistoryRetentionDays);
        Assert.DoesNotContain(viewModel.KeepForOptions, option => option.IsMixed);
    }

    [Fact]
    public void A_reload_that_makes_both_equal_drops_the_mixed_entry()
    {
        var (viewModel, settings) = CreateWithSettings();
        viewModel.LogRetentionDays = 365;
        Assert.Null(viewModel.KeepForDays);

        settings.Current.Logs.RetentionDays = 30;
        settings.Current.HistoryRetentionDays = 30;
        viewModel.ReloadFromSettings();

        Assert.Equal(30, viewModel.KeepForDays);
        Assert.DoesNotContain(viewModel.KeepForOptions, option => option.IsMixed);
    }
}

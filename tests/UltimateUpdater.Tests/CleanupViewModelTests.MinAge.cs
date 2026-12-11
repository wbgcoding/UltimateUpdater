using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    [Fact]
    public void A_saved_row_age_reaches_the_row_when_the_window_opens()
    {
        var settings = CreateSettings();
        settings.Current.CleanupMinFileAgeHours["user-temp"] = 72;

        var row = Find(Create(settings), "user-temp");

        Assert.True(row.HasMinAgeEditor);
        Assert.Equal(TimeSpan.FromHours(72), row.Target.MinFileAge);
        Assert.True(row.MinAgeInDays);
        Assert.Equal(3, row.MinAgeNumber);
    }

    [Fact]
    public void The_unit_is_hours_below_two_days_and_days_from_two_whole_days()
    {
        var row = Find(Create(CreateSettings()), "user-temp");

        Assert.False(row.MinAgeInDays);
        Assert.Equal(24, row.MinAgeNumber);

        row.SetMinAgeHours(47);
        Assert.False(row.MinAgeInDays);

        row.SetMinAgeHours(48);
        Assert.True(row.MinAgeInDays);

        row.SetMinAgeHours(60);
        Assert.False(row.MinAgeInDays);
    }

    [Fact]
    public void Changing_the_age_saves_it_and_clamps_a_temp_row_to_one_hour()
    {
        var settings = CreateSettings();
        var row = Find(Create(settings), "user-temp");

        row.MinAgeNumber = 6;
        Assert.Equal(6, settings.Current.CleanupMinFileAgeHours["user-temp"]);
        Assert.Equal(TimeSpan.FromHours(6), row.Target.MinFileAge);

        row.MinAgeNumber = 0;
        Assert.Equal(1, settings.Current.CleanupMinFileAgeHours["user-temp"]);
    }

    [Fact]
    public void Rows_with_other_ages_have_no_editor()
    {
        var viewModel = Create(CreateSettings());

        Assert.False(Find(viewModel, "recycle-bin").HasMinAgeEditor);
        Assert.False(Find(viewModel, "driver-installer-leftovers").HasMinAgeEditor);
    }
}

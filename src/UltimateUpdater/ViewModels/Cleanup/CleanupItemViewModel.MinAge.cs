using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// The inline "only files older than" age of the temp and cache rows, set like the recycle bin row's.
public sealed partial class CleanupItemViewModel
{
    /// <summary>Told the new age in hours after the user changed it; set by the window's view model, which saves it and re-measures this row.</summary>
    internal Action<CleanupItemViewModel, int>? MinFileAgeChanged { get; set; }

    /// <summary>True for a temp or cache row whose age the user may set.</summary>
    public bool HasMinAgeEditor => CleanupMinFileAge.IsAdjustable(Target);

    /// <summary>The age in hours as the row stands now (zero for a row without an age).</summary>
    public int MinAgeHours => (int)Math.Round((Target.MinFileAge ?? TimeSpan.Zero).TotalHours);

    /// <summary>Shown in days from two days on when it is a whole number of days; otherwise in hours.</summary>
    public bool MinAgeInDays => MinAgeHours >= 48 && MinAgeHours % 24 == 0;

    /// <summary>The number in the box, in the unit <see cref="MinAgeUnitText"/> names.</summary>
    public int MinAgeNumber
    {
        get => MinAgeInDays ? MinAgeHours / 24 : MinAgeHours;
        set
        {
            if (!HasMinAgeEditor)
                return;

            var lower = CleanupMinFileAge.LowerBoundHours(Target) ?? 0;
            var hours = CleanupMinFileAge.Clamp(MinAgeInDays ? value * 24 : value, lower);

            // A number that clamps back to the standing age still redraws the box with the corrected figure.
            if (hours == MinAgeHours)
            {
                OnPropertyChanged(nameof(MinAgeNumber));
                return;
            }

            SetMinAgeHours(hours);
            MinFileAgeChanged?.Invoke(this, hours);
        }
    }

    public string MinAgeLabelText => LocalizationService.Instance["CleanupRecycleAgeLabel"];

    public string MinAgeUnitText => LocalizationService.Instance[MinAgeInDays ? "CleanupRecycleAgeDays" : "CleanupMinAgeHours"];

    public string MinAgeTooltip => LocalizationService.Instance["CleanupMinAgeTooltip"];

    /// <summary>Puts a new age on the row (the window's own saved choice at startup, or the user's edit).</summary>
    internal void SetMinAgeHours(int hours)
    {
        Target = Target with { MinFileAge = TimeSpan.FromHours(hours) };
        OnPropertyChanged(nameof(MinAgeHours));
        OnPropertyChanged(nameof(MinAgeInDays));
        OnPropertyChanged(nameof(MinAgeNumber));
        OnPropertyChanged(nameof(MinAgeUnitText));
    }

    private void RefreshMinAgeText()
    {
        OnPropertyChanged(nameof(MinAgeLabelText));
        OnPropertyChanged(nameof(MinAgeUnitText));
        OnPropertyChanged(nameof(MinAgeTooltip));
    }
}

using System.Globalization;
using UltimateUpdater.Services.App;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.ViewModels.Main;

// The small tags next to a row's name that say something about the update itself (a new main version, ...).
public partial class UpdateRowViewModel
{
    /// <summary>The update goes to a new main version number ("3.9.1" to "4.0.0"): it changes more than usual, so it is never preselected.</summary>
    public bool IsMajorJump => VersionJump.IsMajorJump(InstalledVersion, AvailableVersion);

    public string MajorTagLabel => LocalizationService.Instance["RowTagMajor"];

    public string MajorTagTooltip => LocalizationService.Instance["RowTagMajorTooltip"];

    /// <summary>Windows lists the update under its optional updates: a hint only, the row behaves like any other.</summary>
    public bool IsOptional => Item.IsOptional;

    public string OptionalTagLabel => LocalizationService.Instance["RowTagOptional"];

    public string OptionalTagTooltip => LocalizationService.Instance["RowTagOptionalTooltip"];

    /// <summary>How many days a new version is held back (the setting when the row was created); 0 is off.</summary>
    public int HoldBackDays { get; init; }

    internal TimeProvider HoldBackClock { get; init; } = TimeProvider.System;

    /// <summary>Released fewer than <see cref="HoldBackDays"/> days ago: shown, but not preselected or announced. Never true without a known release date.</summary>
    public bool IsHeldBack => HoldBack.IsHeldBack(EffectivePublishDate, HoldBackDays, HoldBackClock.GetUtcNow());

    public string HeldBackTagLabel => LocalizationService.Instance["RowTagHeldBack"];

    public string HeldBackTagTooltip =>
        EffectivePublishDate is { } released && HoldBack.Until(released, HoldBackDays) is { } until
            ? string.Format(LocalizationService.Instance["RowTagHeldBackTooltip"],
                released.ToLocalTime().ToString("d", CultureInfo.CurrentUICulture),
                until.ToLocalTime().ToString("d", CultureInfo.CurrentUICulture))
            : string.Empty;

    private void RefreshTagText()
    {
        OnPropertyChanged(nameof(MajorTagLabel));
        OnPropertyChanged(nameof(MajorTagTooltip));
        OnPropertyChanged(nameof(OptionalTagLabel));
        OnPropertyChanged(nameof(OptionalTagTooltip));
        OnPropertyChanged(nameof(HeldBackTagLabel));
        OnPropertyChanged(nameof(HeldBackTagTooltip));
    }
}

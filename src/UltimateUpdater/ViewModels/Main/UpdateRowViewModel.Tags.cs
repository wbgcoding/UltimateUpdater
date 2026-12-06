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

    private void RefreshTagText()
    {
        OnPropertyChanged(nameof(MajorTagLabel));
        OnPropertyChanged(nameof(MajorTagTooltip));
        OnPropertyChanged(nameof(OptionalTagLabel));
        OnPropertyChanged(nameof(OptionalTagTooltip));
    }
}

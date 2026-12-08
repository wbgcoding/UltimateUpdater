using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.Main;

// The "always tick" choice of one row: the package is ticked after every search.
public partial class UpdateRowViewModel
{
    /// <summary>The package is on the user's always-tick list; the row menu shows a check mark. No tag on the row itself.</summary>
    [ObservableProperty]
    private bool isAlwaysSelected;

    public string AlwaysSelectHeader => LocalizationService.Instance["AlwaysSelectMenu"];

    public string AlwaysSelectTooltip => LocalizationService.Instance["AlwaysSelectTooltip"];

    private void RefreshAlwaysSelectText()
    {
        OnPropertyChanged(nameof(AlwaysSelectHeader));
        OnPropertyChanged(nameof(AlwaysSelectTooltip));
    }
}

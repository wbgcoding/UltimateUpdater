using CommunityToolkit.Mvvm.ComponentModel;

namespace UltimateUpdater.ViewModels.Cleanup;

// A row that needs administrator rights and was not measured because no helper runs: it says so and offers to measure.
public sealed partial class CleanupItemViewModel
{
    /// <summary>True from the moment a pass left this row without a figure for lack of administrator rights until the next measurement lands. The old figure is gone, so the row never reads as "nothing found".</summary>
    [ObservableProperty]
    private bool isAdminUnmeasured;

    partial void OnIsAdminUnmeasuredChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsAdminUnmeasured));
        RaiseSizeCell();
        _onSelectionChanged();
    }

    /// <summary>The state text and the link show once the row is not busy measuring.</summary>
    public bool ShowsAdminUnmeasured => IsAdminUnmeasured && !IsScanning && !IsWaiting;

    public string NotMeasuredAdminText => LocalizationService.Instance["CleanupNotMeasuredAdmin"];

    public string MeasureWithAdminText => LocalizationService.Instance["CleanupMeasureWithAdmin"];

    /// <summary>The window's "measure this row with administrator rights" command; null on a row built without a window.</summary>
    public System.Windows.Input.ICommand? MeasureWithAdminCommand { get; internal set; }

    private void RefreshAdminMeasureText()
    {
        OnPropertyChanged(nameof(NotMeasuredAdminText));
        OnPropertyChanged(nameof(MeasureWithAdminText));
    }
}

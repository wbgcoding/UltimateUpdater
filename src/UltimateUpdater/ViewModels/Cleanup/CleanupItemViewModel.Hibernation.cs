using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

// The hibernation info row: the size of hiberfil.sys and one switch. Its figures live here and never in Bytes or Files, so no total,
// ring, ticked figure or history entry can pick them up.
public sealed partial class CleanupItemViewModel
{
    /// <summary>True for the one info row; it has no tick box, no scan result and no clean step.</summary>
    public bool IsHibernationInfo => Target.Kind == CleanupKind.HibernationInfo;

    /// <summary>False only for the info row: the window hides its tick box.</summary>
    public bool IsCheckboxVisible => !IsHibernationInfo;

    /// <summary>Whether <see cref="SetHibernation"/> has delivered a state yet.</summary>
    [ObservableProperty]
    private bool hasHibernationState;

    [ObservableProperty]
    private bool hibernationEnabled;

    [ObservableProperty]
    private long hibernationBytes;

    /// <summary>The switch is being run in the elevated helper; the button waits.</summary>
    [ObservableProperty]
    private bool isHibernationBusy;

    /// <summary>The last switch did not work (declined prompt or powercfg failed).</summary>
    [ObservableProperty]
    private bool hibernationFailed;

    /// <summary>The info figure: the file's size while hibernation is on, otherwise the plain statement that it is off.</summary>
    public string HibernationInfoText => HibernationEnabled
        ? ByteSize.Format(HibernationBytes)
        : LocalizationService.Instance["CleanupHibernationIsOff"];

    /// <summary>The button names what a click does, so it flips with the state.</summary>
    public string HibernationButtonText => LocalizationService.Instance[HibernationEnabled ? "CleanupHibernationOff" : "CleanupHibernationOn"];

    public string HibernationFailedText => LocalizationService.Instance["CleanupTargetFailed"];

    /// <summary>The panel shows once a state is known and no measuring is going on.</summary>
    public bool ShowsHibernationPanel => IsHibernationInfo && HasHibernationState && !IsScanning;

    public bool IsHibernationIdle => !IsHibernationBusy;

    /// <summary>Takes a freshly read state; the one place the figures change.</summary>
    internal void SetHibernation(HibernationState state)
    {
        HibernationEnabled = state.Enabled;
        HibernationBytes = state.Bytes;
        HasHibernationState = true;
    }

    partial void OnHibernationEnabledChanged(bool value)
    {
        OnPropertyChanged(nameof(HibernationInfoText));
        OnPropertyChanged(nameof(HibernationButtonText));
    }

    partial void OnHibernationBytesChanged(long value) => OnPropertyChanged(nameof(HibernationInfoText));

    partial void OnHasHibernationStateChanged(bool value) => OnPropertyChanged(nameof(ShowsHibernationPanel));

    partial void OnIsHibernationBusyChanged(bool value) => OnPropertyChanged(nameof(IsHibernationIdle));

    private void RefreshHibernationText()
    {
        OnPropertyChanged(nameof(HibernationInfoText));
        OnPropertyChanged(nameof(HibernationButtonText));
        OnPropertyChanged(nameof(HibernationFailedText));
    }
}

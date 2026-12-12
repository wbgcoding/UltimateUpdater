using CommunityToolkit.Mvvm.ComponentModel;

namespace UltimateUpdater.ViewModels.Main;

/// <summary>The one pill that stands for every healthy source: "29 sources checked". A click on it shows or hides the single pills; while they are all shown it reads "Fewer".</summary>
public sealed partial class PillsSummaryViewModel : ObservableObject
{
    [ObservableProperty]
    private string text = string.Empty;

    /// <summary>"Show every source" while collapsed; empty while every pill is shown.</summary>
    [ObservableProperty]
    private string? tooltip;

    [ObservableProperty]
    private bool isVisible;

    /// <summary>What a screen reader announces for the pill.</summary>
    public override string ToString() => Text;

    /// <summary>True while every pill is shown, so the pill is the way back.</summary>
    [ObservableProperty]
    private bool isExpanded;
}

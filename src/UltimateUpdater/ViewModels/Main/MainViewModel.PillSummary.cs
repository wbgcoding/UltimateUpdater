using System.Windows.Data;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Scan;

namespace UltimateUpdater.ViewModels.Main;

/// <summary>The footer's pill row: healthy sources fold into one summary pill, only the ones worth a look stand on their own.</summary>
public partial class MainViewModel
{
    /// <summary>What the footer row binds to: the summary pill first, then <see cref="PillView"/>.</summary>
    public CompositeCollection PillItems { get; private set; } = new();

    public PillsSummaryViewModel PillsSummary { get; } = new();

    /// <summary>True while the user asked for every source's own pill. Per session only: it is never saved, so each start folds the healthy ones again.</summary>
    public bool ShowAllPills { get; private set; }

    private void InitializePillItems()
    {
        PillItems = new CompositeCollection
        {
            PillsSummary,
            new CollectionContainer { Collection = PillView },
        };

        // A pill added or removed changes the count before any later header refresh gets to it.
        ProviderStatuses.CollectionChanged += (_, _) => UpdatePillsSummary();
    }

    /// <summary>A pill stands on its own when it failed, is running, is downloading its setup, has something to say (<see cref="ProviderStatusViewModel.IsNoteworthy"/>) or is the table's active source filter; "show every source" lifts the rule.</summary>
    internal bool ShowsAsOwnPill(ProviderStatusViewModel pill) =>
        ShowAllPills || pill.IsFilterActive || pill.HasError || pill.State == ProviderScanState.Scanning
        || pill.SetupPercent is not null || pill.IsNoteworthy;

    [RelayCommand]
    private void TogglePills()
    {
        ShowAllPills = !ShowAllPills;
        OnPropertyChanged(nameof(ShowAllPills));
        RefreshPillViewIfKeysChanged();
    }

    /// <summary>Re-words the summary pill from the pills' current states. The row's count is every source that finished (done or failed), the problem count those that failed.</summary>
    private void UpdatePillsSummary()
    {
        var checkedCount = 0;
        var problems = 0;
        var folded = 0;
        foreach (var pill in ProviderStatuses)
        {
            if (pill.State is ProviderScanState.Done or ProviderScanState.Error)
                checkedCount++;
            if (pill.HasError)
                problems++;
            if (pill.State == ProviderScanState.Done && !ShowsAsOwnPill(pill))
                folded++;
        }

        PillsSummary.IsExpanded = ShowAllPills;
        PillsSummary.IsVisible = ShowAllPills || folded > 0;
        PillsSummary.Tooltip = ShowAllPills ? null : Loc["PillsExpandTooltip"];
        PillsSummary.Text = ShowAllPills
            ? Loc["PillsCollapse"]
            : problems > 0
                ? string.Format(Loc["PillsSummaryProblems"], checkedCount, problems)
                : string.Format(Loc["PillsSummary"], checkedCount);
    }
}

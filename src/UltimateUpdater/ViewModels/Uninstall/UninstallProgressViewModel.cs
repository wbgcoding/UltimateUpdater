using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// What the uninstall progress window shows for one run: every row of the run with its state, how far the run is, and
/// the one-line result. The rows are the very objects of the uninstaller's table, so a state set by the runner shows
/// here without a copy. The window owns nothing: closing it never stops the run (the owner keeps going), and a window
/// opened later binds to the same object again.
/// </summary>
public sealed partial class UninstallProgressViewModel : ObservableObject, IDisposable
{
    private readonly IReadOnlyList<UninstallRowViewModel> _rows;

    public UninstallProgressViewModel(UninstallerViewModel owner, IReadOnlyList<UninstallRowViewModel> rows)
    {
        Owner = owner;
        _rows = rows;
        foreach (var row in rows)
            row.PropertyChanged += OnRowChanged;

        owner.PropertyChanged += OnOwnerChanged;
    }

    public LocalizationService Loc => LocalizationService.Instance;

    /// <summary>The uninstaller the run belongs to: the leftover step binds its list and commands through it.</summary>
    public UninstallerViewModel Owner { get; }

    /// <summary>The rows of this run, in the order they were ticked.</summary>
    public IReadOnlyList<UninstallRowViewModel> Rows => _rows;

    public int Total => _rows.Count;

    /// <summary>Rows the run is done with: removed, failed, waiting for a restart, or never started because the run was stopped.</summary>
    public int Finished => _rows.Count(row => row.State is UninstallRowState.Removed or UninstallRowState.Failed
        or UninstallRowState.NeedsRestart or UninstallRowState.NotStarted);

    /// <summary>The bar's value in whole percent; a restore point or a removal in progress counts as not yet done.</summary>
    public int Percent => Total == 0 ? 0 : Finished * 100 / Total;

    /// <summary>Entries gone, a pending restart included (the same count as the uninstaller's summary line).</summary>
    public int RemovedCount => _rows.Count(row => row.State is UninstallRowState.Removed or UninstallRowState.NeedsRestart);

    public int FailedCount => _rows.Count(row => row.State == UninstallRowState.Failed);

    public int NotStartedCount => _rows.Count(row => row.State == UninstallRowState.NotStarted);

    private IEnumerable<UninstallRowViewModel> NeedingRestart => _rows.Where(row => row.State == UninstallRowState.NeedsRestart);

    public bool NeedsRestart => NeedingRestart.Any();

    public string NeedsRestartText => string.Format(Loc["UninstallProgressNeedsRestart"], string.Join(", ", NeedingRestart.Select(row => row.Name)));

    /// <summary>True once the person chose "Later": the restart panel is gone, the note line stays.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRequestRestart))]
    private bool restartPostponed;

    /// <summary>
    /// The restart panel shows only when a removal waits for a restart, nothing else is going on (no run, no leftover
    /// scan or removal, no leftover question open) and the owner can reach the countdown window. It is never ticked or
    /// started by default: the restart is a click.
    /// </summary>
    public bool CanRequestRestart => NeedsRestart && !RestartPostponed && !IsSearch && !Owner.IsBusy && !Owner.HasLeftovers
        && Owner.RestartRequest is not null;

    private string RestartReason => string.Join(", ", NeedingRestart.Select(row => row.Name));

    /// <summary>"Restart now": hands the program names to the owner's restart request (the countdown window); the PC is never restarted from here.</summary>
    [RelayCommand]
    private async Task RestartNow()
    {
        if (!CanRequestRestart || Owner.RestartRequest is not { } request)
            return;

        try
        {
            Owner.Logging.Info("Uninstaller: restart requested");
            await request(RestartReason);
        }
        catch (Exception ex)
        {
            Owner.Logging.Warn($"Uninstaller: restart request failed: {ex.Message}");
        }
    }

    /// <summary>"Later": the panel collapses; the yellow note with the program names stays.</summary>
    [RelayCommand]
    private void RestartLater()
    {
        Owner.Logging.Info("Uninstaller: restart postponed");
        RestartPostponed = true;
    }

    /// <summary>The row being removed right now; empty before the first removal and after the last.</summary>
    public string CurrentName => _rows.FirstOrDefault(row => row.State == UninstallRowState.Running)?.Name ?? string.Empty;

    /// <summary>True from the start of the run until the last removal ended (the restore point step included).</summary>
    public bool IsRunning => Owner.IsRunning;

    public bool IsStopping => Owner.IsStopping;

    /// <summary>The bar is a bar once removals can be counted, a spinner while the restore point is made.</summary>
    public bool IsIndeterminate => IsRunning && Finished == 0 && CurrentName.Length == 0;

    /// <summary>True when this is the window of a leftover search: no program rows, only the found folders.</summary>
    public bool IsSearch => Owner.IsLeftoverSearch;

    /// <summary>The leftover list takes the place of the program rows: after a run once leftovers are found, and always for a search.</summary>
    public bool ShowsLeftoverCard => IsSearch || Owner.ShowsLeftovers;

    public bool ShowsRows => !ShowsLeftoverCard;

    /// <summary>A search that found nothing says so inside the card instead of showing an empty list.</summary>
    public bool ShowsSearchEmpty => IsSearch && !Owner.ShowsLeftovers;

    public string SearchEmptyText => Loc[Owner.LeftoversKept ? "UninstallSearchKept"
        : Owner.LeftoversRemoved > 0 ? "UninstallSearchAllGone" : "UninstallSearchNothing"];

    /// <summary>How long the search runs or ran, "m:ss"; shown while it runs.</summary>
    public string ElapsedText
    {
        get
        {
            if (Owner.SearchStartedAt is not { } started)
                return string.Empty;

            var elapsed = (Owner.SearchEndedAt ?? DateTime.UtcNow) - started;
            return $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
        }
    }

    public bool ShowsElapsed => IsSearch && Owner.IsScanningLeftovers;

    /// <summary>Re-reads the elapsed time; the window's clock calls it every second.</summary>
    public void TickElapsed()
    {
        if (ShowsElapsed)
            OnPropertyChanged(nameof(ElapsedText));
    }

    /// <summary>The headline: what is removed right now while the run goes, the result once it ended.</summary>
    public string HeaderText
    {
        get
        {
            if (IsSearch)
            {
                if (Owner.IsScanningLeftovers)
                    return Loc["UninstallSearchRunning"];

                var found = Owner.LeftoverGroups.Sum(group => group.Items.Count);
                if (found > 0)
                    return string.Format(Loc["UninstallSearchFound"], found);

                if (Owner.LeftoversRemoved > 0)
                    return string.Format(Loc["UninstallSearchDone"], Owner.LeftoversRemoved);

                return Owner.LeftoversKept ? Loc["UninstallSearchKept"] : Loc["UninstallSearchNothing"];
            }

            if (IsRunning)
            {
                if (IsStopping)
                    return Loc["UninstallProgressStopping"];

                return CurrentName.Length > 0
                    ? string.Format(Loc["UninstallProgressRunning"], CurrentName, Math.Min(Finished + 1, Total), Total)
                    : Loc["UninstallProgressPreparing"];
            }

            if (_rows.All(row => row.State is UninstallRowState.Idle or UninstallRowState.Waiting))
                return Loc["UninstallProgressNothing"];

            return NotStartedCount > 0
                ? string.Format(Loc["UninstallProgressStopped"], RemovedCount, FailedCount, NotStartedCount)
                : string.Format(Loc["UninstallProgressDone"], RemovedCount, FailedCount);
        }
    }

    /// <summary>Raises every derived value again: a row changed its state or the owner changed what the run is doing.</summary>
    private void Refresh()
    {
        Owner.RefreshTaskbar();
        foreach (var name in Derived)
            OnPropertyChanged(name);
    }

    private static readonly string[] Derived =
    [
        nameof(Finished), nameof(Percent), nameof(RemovedCount), nameof(FailedCount), nameof(NotStartedCount), nameof(NeedsRestart),
        nameof(NeedsRestartText), nameof(CurrentName), nameof(IsRunning), nameof(IsStopping), nameof(IsIndeterminate), nameof(HeaderText),
        nameof(IsSearch), nameof(ShowsLeftoverCard), nameof(ShowsRows), nameof(ShowsSearchEmpty), nameof(SearchEmptyText), nameof(ElapsedText),
        nameof(ShowsElapsed), nameof(CanRequestRestart),
    ];

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UninstallRowViewModel.State))
            Refresh();
    }

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UninstallerViewModel.IsRunning) or nameof(UninstallerViewModel.IsStopping)
            or nameof(UninstallerViewModel.IsLeftoverSearch) or nameof(UninstallerViewModel.IsScanningLeftovers)
            or nameof(UninstallerViewModel.HasLeftovers) or nameof(UninstallerViewModel.ShowsLeftovers)
            or nameof(UninstallerViewModel.LeftoversRemoved) or nameof(UninstallerViewModel.LeftoversKept)
            or nameof(UninstallerViewModel.IsFinishing) or nameof(UninstallerViewModel.IsRemovingLeftovers))
        {
            Refresh();
        }
    }

    /// <summary>Re-reads every localized text after a language change.</summary>
    public void RefreshText()
    {
        Refresh();
        foreach (var row in _rows)
            row.RefreshText();
    }

    /// <summary>The run was replaced by a new one: this object no longer follows the rows.</summary>
    public void Dispose()
    {
        foreach (var row in _rows)
            row.PropertyChanged -= OnRowChanged;

        Owner.PropertyChanged -= OnOwnerChanged;
    }
}

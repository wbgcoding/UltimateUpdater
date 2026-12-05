using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;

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

    /// <summary>The row being removed right now; empty before the first removal and after the last.</summary>
    public string CurrentName => _rows.FirstOrDefault(row => row.State == UninstallRowState.Running)?.Name ?? string.Empty;

    /// <summary>True from the start of the run until the last removal ended (the restore point step included).</summary>
    public bool IsRunning => Owner.IsRunning;

    public bool IsStopping => Owner.IsStopping;

    /// <summary>The bar is a bar once removals can be counted, a spinner while the restore point is made.</summary>
    public bool IsIndeterminate => IsRunning && Finished == 0 && CurrentName.Length == 0;

    /// <summary>The headline: what is removed right now while the run goes, the result once it ended.</summary>
    public string HeaderText
    {
        get
        {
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
        foreach (var name in Derived)
            OnPropertyChanged(name);
    }

    private static readonly string[] Derived =
    [
        nameof(Finished), nameof(Percent), nameof(RemovedCount), nameof(FailedCount), nameof(NotStartedCount), nameof(NeedsRestart),
        nameof(NeedsRestartText), nameof(CurrentName), nameof(IsRunning), nameof(IsStopping), nameof(IsIndeterminate), nameof(HeaderText),
    ];

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UninstallRowViewModel.State))
            Refresh();
    }

    private void OnOwnerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UninstallerViewModel.IsRunning) or nameof(UninstallerViewModel.IsStopping))
            Refresh();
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

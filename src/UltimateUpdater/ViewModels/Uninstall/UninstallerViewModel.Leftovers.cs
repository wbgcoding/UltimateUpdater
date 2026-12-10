using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Formatting;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// After a run: what the removed programs left behind (folders, registry keys, shortcuts), listed per program with a
/// checkbox each (only a certain match starts ticked), and the one-line summary of the whole run.
/// </summary>
public sealed partial class UninstallerViewModel
{
    /// <summary>The task of the current leftover scan or removal, so a test (or a closing app) can await it.</summary>
    public Task? LeftoverTask { get; private set; }

    public ObservableCollection<UninstallLeftoverGroupViewModel> LeftoverGroups { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLeftovers))]
    private bool isScanningLeftovers;

    [ObservableProperty]
    private bool isRemovingLeftovers;

    /// <summary>How many leftovers this run's removals took away; part of the summary.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryText))]
    private int leftoversRemoved;

    /// <summary>True once the person chose to keep the leftovers that were found: a search then says so instead of "nothing found".</summary>
    [ObservableProperty]
    private bool leftoversKept;

    /// <summary>True once this run's leftover removal moved something into the quarantine: the line that says so is shown.</summary>
    [ObservableProperty]
    private bool leftoversRestorable;

    public string RestorableText => Loc["UninstallerLeftoversRestorable"];

    /// <summary>True when the last leftover removal threw: the panel would otherwise return to how it was and the user would think the removal ran. Cleared by the next removal or run.</summary>
    [ObservableProperty]
    private bool leftoversFailed;

    public string LeftoversFailedText => Loc["UninstallerLeftoversFailed"];

    /// <summary>What this run's leftover removals freed so far, in bytes; the "at least" form is used when a removed folder was too big to measure in full.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLeftoversFreed), nameof(LeftoversFreedText))]
    private long leftoversFreedBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LeftoversFreedText))]
    private bool leftoversFreedIsLowerBound;

    public bool HasLeftoversFreed => LeftoversFreedBytes > 0;

    public string LeftoversFreedText => string.Format(Loc["UninstallerLeftoversFreed"], ByteSize.Format(LeftoversFreedBytes, LeftoversFreedIsLowerBound));

    /// <summary>True from the end of a run on: the summary line is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary), nameof(SummaryText))]
    private bool runFinished;

    /// <summary>Anything is going on that the window must not be rebuilt over: the removals, the wrap-up after them, the leftover scan or removal, or a program's own change window.</summary>
    public bool IsBusy => IsRunning || IsFinishing || IsScanningLeftovers || IsRemovingLeftovers || IsChanging;

    public bool HasLeftovers => LeftoverGroups.Count > 0;

    public bool ShowsLeftovers => HasLeftovers || IsScanningLeftovers;

    public bool HasSummary => RunFinished;

    public int SelectedLeftoverCount => LeftoverGroups.Sum(group => group.Items.Count(item => item.IsSelected));

    public bool CanRemoveLeftovers => SelectedLeftoverCount > 0 && !IsBusy;

    private IEnumerable<LeftoverItem> SelectedLeftoverItems =>
        LeftoverGroups.SelectMany(group => group.Items).Where(item => item.IsSelected).Select(item => item.Item);

    /// <summary>What removing the ticked leftovers frees, from the sizes the scan measured; empty when none of them has one.</summary>
    public bool HasLeftoversFrees => SelectedLeftoverItems.Any(item => item.SizeBytes > 0);

    public string LeftoversFreesText
    {
        get
        {
            var sized = SelectedLeftoverItems.Where(item => item.SizeBytes > 0).ToList();
            return string.Format(
                Loc["UninstallerLeftoversFrees"], ByteSize.Format(sized.Sum(item => item.SizeBytes), sized.Any(item => item.IsLowerBound)));
        }
    }

    /// <summary>"3 removed, 1 failed, 2 leftovers removed": entries gone (a pending restart counts as gone), entries that failed, leftovers taken away since.</summary>
    public string SummaryText => string.Format(
        Loc["UninstallerSummary"],
        _all.Count(row => row.State is UninstallRowState.Removed or UninstallRowState.NeedsRestart),
        _all.Count(row => row.State == UninstallRowState.Failed),
        LeftoversRemoved);

    private void OnLeftoverSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedLeftoverCount));
        OnPropertyChanged(nameof(CanRemoveLeftovers));
        OnPropertyChanged(nameof(HasLeftoversFrees));
        OnPropertyChanged(nameof(LeftoversFreesText));
        RemoveLeftoversCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void SelectAllLeftovers() => SetLeftoverTicks(true);

    [RelayCommand]
    private void SelectNoLeftovers() => SetLeftoverTicks(false);

    private void SetLeftoverTicks(bool ticked)
    {
        // The ticks of a removal that is going on stay as they were when it started.
        if (IsBusy)
            return;

        foreach (var item in LeftoverGroups.SelectMany(group => group.Items))
            item.IsSelected = ticked;
    }

    /// <summary>"Behalten": the user leaves what was found where it is. The list closes; the summary of the run stays.</summary>
    [RelayCommand]
    private void KeepLeftovers()
    {
        if (IsBusy)
            return;

        LeftoversKept = LeftoverGroups.Count > 0;
        LeftoverGroups.Clear();
        UpdateLeftoverState();
    }

    internal void UpdateLeftoverState()
    {
        OnPropertyChanged(nameof(HasLeftovers));
        OnPropertyChanged(nameof(ShowsLeftovers));
        OnPropertyChanged(nameof(HasPendingProgress));
        OnPropertyChanged(nameof(CanSearchLeftovers));
        SearchLeftoversCommand.NotifyCanExecuteChanged();
        OnLeftoverSelectionChanged();
    }

    private void ClearLeftovers()
    {
        LeftoverGroups.Clear();
        _residue = [];
        LeftoversRemoved = 0;
        LeftoversKept = false;
        LeftoversFreedBytes = 0;
        LeftoversFreedIsLowerBound = false;
        LeftoversRestorable = false;
        LeftoversFailed = false;
        RunFinished = false;
        IsLeftoverSearch = false;
        UpdateLeftoverState();
    }

    /// <summary>
    /// Fills the list from a scan. <paramref name="unticked"/> names the items the user had switched off before a rescan,
    /// which stay off; every other item starts ticked only when the scan was certain of it.
    /// </summary>
    private void SetLeftovers(IReadOnlyList<UninstallLeftoverGroup> groups, ISet<string>? unticked = null)
    {
        LeftoverGroups.Clear();
        foreach (var group in groups)
        {
            var items = group.Items.Select(item =>
            {
                var key = $"{item.Kind}|{item.Path}";
                return new UninstallLeftoverItemViewModel(item, item.Preselected && unticked?.Contains(key) != true, OnLeftoverSelectionChanged)
                {
                    Opener = RowActions.LaunchFolder,
                };
            });
            LeftoverGroups.Add(new UninstallLeftoverGroupViewModel(group.Entry, items));
        }

        AttachResidue();
        UpdateLeftoverState();
    }

    /// <summary>Looks for what the removed entries left behind. A failed scan shows no leftovers and says nothing: the run itself already succeeded.</summary>
    private async Task ScanLeftoversAsync(IReadOnlyList<UninstallRowViewModel> removedRows)
    {
        if (removedRows.Count == 0)
            return;

        IsScanningLeftovers = true;
        UpdateLeftoverState();
        try
        {
            var removed = removedRows.Select(row => row.Entry).ToList();

            // The residue read runs beside the folder scan; its failure never costs the leftovers (it logs and answers nothing).
            var residueRead = FindResidueAsync(removed);
            IReadOnlyList<UninstallLeftoverGroup> groups;
            try
            {
                groups = await _backend.FindLeftoversAsync(removed, CancellationToken.None);
            }
            catch
            {
                _residue = await residueRead;
                throw;
            }

            _residue = await residueRead;
            SetLeftovers(groups);
        }
        catch (Exception ex)
        {
            _logging.Warn($"Leftover scan failed: {ex.Message}");
            SetLeftovers([]);
        }
        finally
        {
            IsScanningLeftovers = false;
            UpdateLeftoverState();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRemoveLeftovers))]
    private Task RemoveLeftovers()
    {
        if (!CanRemoveLeftovers)
            return Task.CompletedTask;

        return LeftoverTask = RemoveLeftoversAsync();
    }

    private async Task RemoveLeftoversAsync()
    {
        var picks = LeftoverGroups
            .Select(group => new UninstallLeftoverGroup(
                group.Entry, [.. group.Items.Where(item => item.IsSelected).Select(item => item.Item)]))
            .Where(group => group.Items.Count > 0)
            .ToList();
        var unticked = LeftoverGroups.SelectMany(group => group.Items).Where(item => !item.IsSelected).Select(item => item.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = LeftoverGroups.Select(group => group.Entry).ToList();

        LeftoversFailed = false;
        IsRemovingLeftovers = true;
        OnLeftoverSelectionChanged();
        try
        {
            var result = IsLeftoverSearch
                ? await _backend.RemoveOldProgramFoldersAsync([.. picks.SelectMany(group => group.Items).Select(item => item.Path)], CancellationToken.None)
                : await _backend.RemoveLeftoversAsync(picks, CancellationToken.None);
            LeftoversRemoved += result.Removed;
            LeftoversFreedBytes += result.FreedBytes;
            LeftoversFreedIsLowerBound |= result.FreedIsLowerBound;
            _logging.Event(
                ActivityLog.Uninstall,
                ActivityLog.UninstallLeftovers(picks.Select(group => group.Entry.Name), result.Removed, result.FreedBytes));
            if (result.QuarantinedOrEmpty.Count > 0)
                LeftoversRestorable = true;
            if (result.Skipped > 0)
                _logging.Warn($"Uninstaller: {result.Skipped} leftover(s) could not be removed and stay listed.");

            // Whatever is still there (kept, failed, unticked) is shown again; what is gone drops out.
            try
            {
                var rest = IsLeftoverSearch ? await DiscoverOldProgramFoldersAsync() : await _backend.FindLeftoversAsync(entries, CancellationToken.None);
                SetLeftovers(rest, unticked);
            }
            catch (Exception ex)
            {
                // The removal itself worked: a failed look afterwards must not turn it into "failed" nor bring the removed items back.
                _logging.Warn($"Leftover rescan after the removal failed: {ex.Message}");
                DropRemovedLeftovers(picks, result);
            }
        }
        catch (Exception ex)
        {
            _logging.Warn($"Leftover removal failed: {ex.Message}");
            LeftoversFailed = true;
        }
        finally
        {
            IsRemovingLeftovers = false;
            OnLeftoverSelectionChanged();
        }
    }

    /// <summary>
    /// Without a rescan the removed items leave the list by what is known: all ticked ones when every one went away,
    /// none when some stayed (which ones is not known, so they all stay listed).
    /// </summary>
    private void DropRemovedLeftovers(IReadOnlyList<UninstallLeftoverGroup> picks, UninstallLeftoverResult result)
    {
        if (result.Skipped > 0)
            return;

        var gone = picks.SelectMany(group => group.Items).ToHashSet();
        foreach (var group in LeftoverGroups.ToList())
        {
            foreach (var item in group.Items.Where(item => gone.Contains(item.Item)).ToList())
                group.Items.Remove(item);

            if (group.Items.Count == 0 && !group.HasResidue)
                LeftoverGroups.Remove(group);
        }

        UpdateLeftoverState();
    }

    private void RefreshLeftoverText()
    {
        foreach (var item in LeftoverGroups.SelectMany(group => group.Items))
            item.RefreshText();

        foreach (var row in LeftoverGroups.SelectMany(group => group.Residue))
            row.RefreshText();

        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(RestorableText));
        OnPropertyChanged(nameof(LeftoversFailedText));
        OnPropertyChanged(nameof(LeftoversFreesText));
        OnPropertyChanged(nameof(LeftoversFreedText));
    }
}

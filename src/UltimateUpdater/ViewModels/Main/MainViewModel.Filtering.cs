using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.ViewModels.Main;

// What the table shows: search, filters, sorting, grouping and selection state, and the header summary
// derived from them.
public partial class MainViewModel
{
    [ObservableProperty]
    private string searchQuery = string.Empty;

    [ObservableProperty]
    private bool showOnlyCritical;

    /// <summary>Brings the ignored and snoozed rows back into the table, marked with their badge. Off by default: an ignored update is one the user already decided about.</summary>
    [ObservableProperty]
    private bool showIgnored;

    partial void OnShowIgnoredChanged(bool value)
    {
        _settings.Current.Ui.ShowIgnored = value;
        Persist();
        ApplyFilter();
    }

    /// <summary>Hides the whole "Manual update" category (stores, launchers). Those sources have no pill, so only the table, the counts and the headline change.</summary>
    [ObservableProperty]
    private bool hideManual;

    /// <summary>The filter chip's polarity: lit means manual rows shown, like the ignored chip. The persisted setting stays <see cref="HideManual"/>; this is its mirror image.</summary>
    public bool ShowManual
    {
        get => !HideManual;
        set => HideManual = !value;
    }

    partial void OnHideManualChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowManual));
        _settings.Current.Ui.HideManual = value;
        Persist();
        ApplyFilter();
        RefreshHeader();
    }

    public RangeObservableCollection<UpdateRowViewModel> Updates { get; } = [];

    /// <summary>What the table shows: the filtered subset of <see cref="Updates"/>, kept in step by <see cref="SyncVisible"/>. <see cref="UpdatesView"/> is built over it (see the note there for why filtering is not a filter callback).</summary>
    private readonly RangeObservableCollection<UpdateRowViewModel> _visible = [];

    /// <summary>Membership of <see cref="_visible"/> in O(1): the diff runs on every keystroke.</summary>
    private readonly HashSet<UpdateRowViewModel> _visibleSet = [];

    /// <summary>Counts what is on screen, not what was found, so a search with no match shows the "nothing found" card. Includes <see cref="ManualOnlyView"/>: a search matching only a manual-open row must not show that card above a non-empty compact block.</summary>
    public bool HasResults => UpdatesView.Cast<object>().Any() || HasManualOnlyResults;

    /// <summary>Whether the compact block has anything to show right now.</summary>
    public bool HasManualOnlyResults => ManualOnlyView.Cast<object>().Any();

    /// <summary>The rows the user can see. Everything about selecting, counting and installing goes through this: the raw collection would let "select all" during a search pick up hidden rows, and an ignored update that turned critical could be reselected and installed unseen.</summary>
    private IEnumerable<UpdateRowViewModel> VisibleRows => UpdatesView.Cast<UpdateRowViewModel>();

    /// <summary>Counts what the table shows as updates: not ignored, not folded into another row, from a source that is switched on. The headline and the interval balloon both count through this so they never promise more than the table lists. Duplicates are folded by their own key rather than <see cref="_mergedAway"/>, which is built only from rows passing the view filters: with a filter on, a package offered by two sources would be counted twice.</summary>
    private int VisibleUpdateCount(Func<UpdateRowViewModel, bool> counts) => VisibleUpdates(counts).Count;

    /// <summary>The rows <see cref="VisibleUpdateCount"/> counts, one per package (the first of a duplicate group).</summary>
    private List<UpdateRowViewModel> VisibleUpdates(Func<UpdateRowViewModel, bool> counts) =>
        NotIgnored
            .Where(u => IsSourceEnabled(u.Item.SourceId) && counts(u))
            .GroupBy(u => SourceRank.DuplicateKey(u.Item) ?? PackageKey(u.Item), StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();

    /// <summary>True when at least one source that could have run is switched on and every such source ended in error: nothing was checked, and "up to date" would misreport a clean machine. Pills for absent tools and cancelled sources checked nothing either way and do not count.</summary>
    private bool EveryEnabledSourceFailed
    {
        get
        {
            var enabled = ProviderStatuses
                .Where(p => IsSourceEnabled(p.SourceId)
                    && p.State is not (ProviderScanState.NotInstalled or ProviderScanState.Cancelled))
                .ToList();
            return enabled.Count > 0 && enabled.All(p => p.State == ProviderScanState.Error);
        }
    }

    /// <summary>The one line that tells the user where they stand.</summary>
    public string HeadlineText
    {
        get
        {
            if (IsScanning)
                return Loc["HeadlineScanning"];

            // What the table still lists as an update: installable rows plus those queued or running (a mid-install row is an update until it succeeds), so the headline does not shrink while a batch works.
            var total = VisibleUpdateCount(u => u.Item.CanInstall
                && (u.CanInstall || u.InstallState is RowInstallState.Queued or RowInstallState.Running));
            if (total == 0)
            {
                if (!HasScanResult)
                    return Loc["HeadlineNotChecked"];

                return EveryEnabledSourceFailed ? Loc["HeadlineNoSourceChecked"] : Loc["HeadlineUpToDate"];
            }

            // The singular has its own string in both languages.
            return string.Format(Loc[total == 1 ? "HeadlineUpdatesOne" : "HeadlineUpdates"], total);
        }
    }

    /// <summary>"3 critical" beside the headline, over the same rows the headline counts. The leading space adds to the one between the two runs. Empty while scanning or when none is critical.</summary>
    public string HeadlineCriticalText
    {
        get
        {
            if (IsScanning)
                return "";

            var critical = VisibleUpdateCount(u => u.Item.CanInstall && u.IsCritical
                && (u.CanInstall || u.InstallState is RowInstallState.Queued or RowInstallState.Running));
            return critical == 0 ? "" : " " + string.Format(Loc["HeadlineCritical"], critical);
        }
    }

    public string SubheadlineText
    {
        get
        {
            if (IsScanning)
            {
                if (ScanProgressTotal == 0)
                    return Loc["SubheadlineScanning"];

                var progress = string.Format(
                    Loc[ScanProgressTotal == 1 ? "SubheadlineScanningProgressOne" : "SubheadlineScanningProgress"],
                    ScanProgressDone, ScanProgressTotal);

                // Which sources are working right now, not merely pending, so the line moves as each finishes.
                var running = ProviderStatuses
                    .Where(p => p.State == ProviderScanState.Scanning)
                    .Select(p => p.DisplayName)
                    .ToList();

                return running.Count > 0
                    ? string.Format(
                        Loc["SubheadlineScanningWithSources"],
                        progress,
                        string.Format(Loc["SubheadlineScanningSources"], string.Join(LabelValue.ListSeparator, running)))
                    : progress;
            }

            // Nothing to say once a scan is done: the headline, the critical badge and the footer's selection summary carry the numbers.
            return string.Empty;
        }
    }

    /// <summary>True when a filter is hiding everything found; checked against the raw <see cref="Updates"/>, never <see cref="NotIgnored"/>.</summary>
    public bool IsFilterHidingEverything => Updates.Any() && !HasResults;

    /// <summary>Whether the table has anything to say about the machine: a scan finished or a saved result loaded this session, or rows are on screen (an ignored or snoozed set of them is a real "nothing left to do").</summary>
    public bool HasScanResult => _scanResultKnown || Updates.Count > 0;

    /// <summary>Before any result exists the empty table is not an answer, so the empty state offers the scan itself. Hidden while one runs: the toolbar button shows that.</summary>
    public bool ShowNotCheckedPrompt => !HasScanResult && !IsScanning;

    /// <summary>"Nothing found", "not looked for yet" and "nothing matches what you typed" are different situations.</summary>
    public string EmptyStateText => IsFilterHidingEverything
        ? Loc["EmptyStateFiltered"]
        : ShowNotCheckedPrompt ? Loc["EmptyStateNotChecked"] : Loc["EmptyState"];

    /// <summary>Called wherever the filter is re-evaluated, since both of these follow the view.</summary>
    private void RefreshFilteredState()
    {
        OnPropertyChanged(nameof(HasManualOnlyResults));
        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(HasScanResult));
        OnPropertyChanged(nameof(ShowNotCheckedPrompt));
        OnPropertyChanged(nameof(IsFilterHidingEverything));
        OnPropertyChanged(nameof(HasResettableFilter));
        OnPropertyChanged(nameof(ShowResetFilters));
    }

    /// <summary>Test-only counter, incremented once per <see cref="RefreshHeader"/> run.</summary>
    internal int RefreshHeaderRunCountForTest;

    /// <param name="resortManualOnly">False on the scan drain's tick, which runs five times a second. A Refresh raises a Reset and the compact block regenerates its containers, closing an open context menu and dropping keyboard focus. The drain only adds rows and the view places an add in sort order itself; only an existing row's key moving (an ignore toggle) needs the re-apply.</param>
    private void RefreshHeader(bool resortManualOnly = true)
    {
        RefreshHeaderRunCountForTest++;
        OnPropertyChanged(nameof(HeadlineText));
        OnPropertyChanged(nameof(HeadlineCriticalText));
        OnPropertyChanged(nameof(SubheadlineText));
        RefreshFilteredState();
        RefreshPillOpenCounts();
        RefreshPillViewIfKeysChanged();
        // IsIgnored is a sort key (ignored rows sink to the bottom) but not a live-sorting property, so a toggle needs an explicit re-apply.
        if (resortManualOnly)
            RefreshViewSafely(ManualOnlyView, nameof(ManualOnlyView));
        OnPropertyChanged(nameof(ScanProgressDone));
        OnPropertyChanged(nameof(ScanProgressTotal));
        RefreshTrayStatus();
    }

    /// <summary>Refreshes a view and swallows the failure. Under CPU contention a WPF <see cref="ListCollectionView"/> can throw a bare <see cref="NullReferenceException"/> from its own refresh code, a framework timing hazard rather than a bug in the call order. <see cref="RefreshHeader"/> runs from <see cref="FinishScanUiAsync"/> right before <see cref="RemoveStaleRows"/>, the cache save and clearing <see cref="IsScanning"/>: an escaping exception would skip those and ScanAsync's <c>_scanGate.Release()</c>, wedging every later scan. A missed repaint is cosmetic and heals on the next tick.</summary>
    private bool RefreshViewSafely(ICollectionView view, string name)
    {
        try
        {
            view.Refresh();
            return true;
        }
        catch (Exception ex)
        {
            _logging.Warn($"{name}.Refresh() failed and was skipped for this tick: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Each pill's sort and filter keys as <see cref="PillView"/> last applied them.</summary>
    private Dictionary<ProviderStatusViewModel, (int RunningRank, bool ShowsAsOwnPill, string DisplayName)> _pillViewKeys = [];

    /// <summary>A Refresh raises a Reset and the pills' ItemsControl rebuilds every pill button, closing an open tooltip or menu and dropping a click in progress, which on the flush tick would happen several times a second. The view needs one only when a key it sorts or filters by changed (<see cref="ProviderStatusViewModel.RunningRank"/>, whether the pill stands on its own, the name). A pill is added before its first status is applied, so one not seen here yet counts as a change. The summary pill's wording is cheap and is updated every time.</summary>
    private void RefreshPillViewIfKeysChanged()
    {
        UpdatePillsSummary();

        var keys = new Dictionary<ProviderStatusViewModel, (int RunningRank, bool ShowsAsOwnPill, string DisplayName)>(ProviderStatuses.Count);
        var changed = false;
        foreach (var pill in ProviderStatuses)
        {
            var key = (pill.RunningRank, ShowsAsOwnPill(pill), pill.DisplayName);
            keys[pill] = key;
            if (!_pillViewKeys.TryGetValue(pill, out var applied) || applied != key)
                changed = true;
        }

        // A pill that left the list changed the row too.
        if (keys.Count != _pillViewKeys.Count)
            changed = true;

        // Recorded only once the view really applied them: a failed refresh is retried next time.
        if (changed && !RefreshViewSafely(PillView, nameof(PillView)))
            return;

        _pillViewKeys = keys;
    }

    /// <summary>Grouped and filtered view the table binds to; Updates stays the unfiltered source.</summary>
    public ICollectionView UpdatesView { get; }

    /// <summary>The manual-open rows' compact block: a second, independent <see cref="ListCollectionView"/> over the same visible collection, not a GroupStyleSelector.</summary>
    public ICollectionView ManualOnlyView { get; }

    partial void OnShowOnlyCriticalChanged(bool value) => ApplyFilter();

    /// <summary>The "keeps failing" filter chip: collects every row the three-strikes tally promoted to <see cref="RowInstallState.NeedsManualWork"/>. Session-only, like <see cref="ShowOnlyCritical"/>; turning it off returns to the normal view and leaves the rows untouched.</summary>
    [ObservableProperty]
    private bool showOnlyPersistentFailures;

    partial void OnShowOnlyPersistentFailuresChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowPersistentFailureFilter));
        ApplyFilter();
    }

    /// <summary>Rows the table folded into another because they are the same update from a second source. They stay in <see cref="Updates"/>, since a scan still knows them and they return when the winning source drops out; they just get no line of their own.</summary>
    private readonly HashSet<UpdateRowViewModel> _mergedAway = [];

    private bool ComputeVisible(UpdateRowViewModel row) => PassesFilters(row) && !_mergedAway.Contains(row);

    private bool PassesFilters(UpdateRowViewModel row)
    {
        // Attached once per row, the first time it reaches a filter pass, long before it can change state.
        WatchPersistentFailureState(row);

        // Ignored rows stay out of the table unless the user asks to see them; they then show marked.
        if (IsIgnored(row.Item) && !ShowIgnored)
            return false;

        // A snoozed row is hidden exactly like an ignored one, by the same switch.
        if (IsSnoozed(row.Item) && !ShowIgnored)
            return false;

        // The whole "Manual update" category can be hidden as one.
        if (HideManual && row.IsManualOnly)
            return false;

        // A source switched off from its pill drops out of the table at once.
        if (!IsSourceEnabled(row.Item.SourceId))
            return false;

        // The pill filter: one source's rows only.
        if (SourceFilter is not null && !IsSourceFilterFor(row.Item.SourceId))
            return false;

        if (ShowOnlyCritical && !row.IsCritical)
            return false;

        // A positive filter like ShowOnlyCritical above, but it also drops an ignored row: once ignored, the point of collecting it (deciding what to do) is done, and it would otherwise sit in this view with no way to make it go.
        if (ShowOnlyPersistentFailures && (row.InstallState != RowInstallState.NeedsManualWork || IsIgnored(row.Item)))
            return false;

        return MatchesQueryCached(row);
    }

    /// <summary>The search match is the expensive part of the filter (a fuzzy score per row and field) and every pass asks for it twice per row, in <see cref="RecomputeDuplicates"/> and <see cref="SyncVisible"/>. It depends only on the row and the query, so it is computed once per pass. Cleared at the start of each pass because a row's name can change under it (enrichment, language switch) while the query stays.</summary>
    private readonly Dictionary<UpdateRowViewModel, bool> _queryMatchCache = [];

    private bool MatchesQueryCached(UpdateRowViewModel row)
    {
        if (_queryMatchCache.TryGetValue(row, out var matches))
            return matches;

        matches = UpdateFilter.MatchesQuery(SearchQuery, row.Name, row.Item.Id, row.SourceDisplay, row.Publisher);
        _queryMatchCache[row] = matches;
        return matches;
    }

    /// <summary>Neither a running scan nor a running batch blocks this: selected rows join the running batch through EnqueueInstall instead of starting a second one (the single drain loop in RunInstallLoopAsync). Computed once per <see cref="RefreshSelectionState"/> pass.</summary>
    public bool CanInstallSelected => _canInstallSelected;
    private bool _canInstallSelected;

    /// <summary>True when every visible installable row is ticked; drives the "Clear selection" wording. Computed once per <see cref="RefreshSelectionState"/> pass.</summary>
    private bool AreAllVisibleSelected => _areAllVisibleSelected;
    private bool _areAllVisibleSelected;

    /// <summary>The header checkbox's tooltip and accessible name: "Clear selection" once everything visible is ticked, "Select all" otherwise.</summary>
    public string SelectAllTooltip => Loc[_areAllVisibleSelected ? "SelectAllClear" : "SelectAllButton"];

    /// <summary>How much is selected; empty when nothing is. Computed once per <see cref="RefreshSelectionState"/> pass.</summary>
    public string SelectionSummary => _selectionSummary;
    private string _selectionSummary = string.Empty;

    /// <summary>Set around a bulk selection change (SelectAll, SelectCategory, a source toggle's unselect sweep) so TrackSelection's per-row hop into <see cref="RefreshSelectionState"/> is skipped; the caller runs it once afterwards. Otherwise ticking N rows costs N passes, each O(N).</summary>
    private bool _suppressSelectionRefresh;

    /// <summary>Test-only counter, incremented once per real <see cref="RefreshSelectionState"/> run: proves a bulk selection change costs one pass.</summary>
    internal int RefreshSelectionStateRunCountForTest;

    /// <summary>The single place the six selection-derived properties (<see cref="CanInstallSelected"/>, <see cref="HasSelection"/>, <see cref="AreAllVisibleSelected"/>, <see cref="AllVisibleSelected"/>, <see cref="SelectAllTooltip"/>, <see cref="SelectionSummary"/>) are recomputed, walking the visible rows once instead of each getter on every binding refresh. Called wherever a selection or the visible set can change. Internal so a test that adds rows directly, bypassing the scan's per-row subscription, can wire the same invalidation.</summary>
    internal void RefreshSelectionState()
    {
        RefreshSelectionStateRunCountForTest++;
        var visible = VisibleRows.ToList();
        var installable = visible.Where(u => u.CanInstall).ToList();
        var selected = visible.Where(u => u.IsSelected).ToList();
        var selectedInstallable = installable.Where(u => u.IsSelected).ToList();
        var selectedInstallableCount = selectedInstallable.Count;

        _hasSelection = selected.Count > 0;
        // A ticked row that cannot install (a failed uninstall, a row mid-run) must not keep the button on: it would queue nothing, or reinstall what the user just removed.
        _canInstallSelected = selectedInstallableCount > 0;
        _areAllVisibleSelected = installable.Count > 0 && selectedInstallableCount == installable.Count;
        _allVisibleSelected = installable.Count == 0
            ? false
            : selectedInstallableCount == 0 ? false : selectedInstallableCount == installable.Count ? true : null;
        if (selectedInstallableCount == 0)
            _selectionSummary = string.Empty;
        else
        {
            var criticalCount = selectedInstallable.Count(u => u.IsCritical);
            var baseText = criticalCount > 0
                ? string.Format(Loc["SelectionSummaryWithCritical"], selectedInstallableCount, criticalCount)
                : string.Format(Loc["SelectionSummary"], selectedInstallableCount);

            // Pre-install preview: the combined download size of the selection as it becomes known (enrichment fills sizes in after the scan); shown only once there is a real total.
            var totalBytes = selectedInstallable.Sum(u => u.DownloadSizeBytes ?? 0L);
            _selectionSummary = totalBytes > 0
                ? baseText + string.Format(Loc["SelectionSummarySizeSuffix"], ByteSize.Format(totalBytes))
                : baseText;

            var adminCount = selectedInstallable.Count(u => u.NeedsAdmin);
            if (adminCount > 0)
                _selectionSummary += " · " + (adminCount == 1
                    ? Loc["SelectionSummaryAdminOne"]
                    : string.Format(Loc["SelectionSummaryAdmin"], adminCount));
        }

        OnPropertyChanged(nameof(CanInstallSelected));
        OnPropertyChanged(nameof(SelectionSummary));
        OnPropertyChanged(nameof(AllVisibleSelected));
        OnPropertyChanged(nameof(SelectAllTooltip));
        OnPropertyChanged(nameof(HasSelection));

        SelectionVersion++;
        OnPropertyChanged(nameof(SelectionVersion));
    }

    /// <summary>Whether anything is selected, so the summary text can be hidden when nothing is. Computed once per <see cref="RefreshSelectionState"/> pass.</summary>
    public bool HasSelection => _hasSelection;
    private bool _hasSelection;

    /// <summary>Bumped on every selection change. A CollectionViewGroup raises nothing when a row inside it is ticked, so the category checkboxes bind to this next to their group to be re-evaluated.</summary>
    public int SelectionVersion { get; private set; }

    /// <summary>Tri-state for the header's select-all checkbox: all visible installable rows ticked (true), none (false), some (null, the indeterminate box). Bound one-way; the click runs SelectAll, which toggles. False when nothing installable is on screen. Computed once per <see cref="RefreshSelectionState"/> pass.</summary>
    public bool? AllVisibleSelected => _allVisibleSelected;
    private bool? _allVisibleSelected;

    /// <summary>Re-filtering re-groups and rebuilds every row container, far too much for every keystroke. The debounce lives on the binding (the search box binds with Delay), so the view model stays synchronous: setting SearchQuery filters at once, which keeps it testable without a message pump.</summary>
    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    /// <summary>Test-only counter, incremented once per real <see cref="ApplyFilter"/> run: proves a bulk operation costs one filter pass.</summary>
    internal int ApplyFilterRunCountForTest;

    /// <summary>Re-runs the filter and tells the view what is left of the table.</summary>
    private void ApplyFilter()
    {
        ApplyFilterRunCountForTest++;
        _queryMatchCache.Clear();
        RecomputeDuplicates();
        SyncVisible();
        RecomputeAutoHiddenMainColumns();
        RefreshFilteredState();

        // Snoozing, un-snoozing, "show ignored" and the manual toggle all end here, and each moves the chip's count.
        NotifyPersistentFailureCountChanged();

        // A filter change touches no row's own properties, so the selection-summary properties need an explicit refresh.
        RefreshSelectionState();
    }

    /// <summary>Folds rows that are the same update from a second source into one line: strict key, filtered rows only, rank breaks ties.</summary>
    private static bool LeavesFold(UpdateRowViewModel row) => row.InstallState is RowInstallState.Failed
        or RowInstallState.Stuck or RowInstallState.HandedOff or RowInstallState.NeedsManualWork
        or RowInstallState.Cancelled;

    private void RecomputeDuplicates()
    {
        _mergedAway.Clear();

        var candidates = new Dictionary<string, List<UpdateRowViewModel>>(StringComparer.Ordinal);

        foreach (var row in Updates)
        {
            // An ignored or snoozed row (visible with "show ignored" on) must not win the fold: it would swallow the installable copy from another source and cannot be installed itself. A row that failed, got stuck, was handed off or stopped shows as its own line, or its outcome would stay invisible until the next scan.
            if (!PassesFilters(row) || IsIgnored(row.Item) || IsSnoozed(row.Item) || LeavesFold(row)
                || SourceRank.DuplicateKey(row.Item) is not { } key)
                continue;

            if (!candidates.TryGetValue(key, out var group))
                candidates[key] = group = [];

            group.Add(row);
        }

        var partners = new Dictionary<UpdateRowViewModel, IReadOnlyList<UpdateRowViewModel>>();
        foreach (var group in candidates.Values)
        {
            if (group.Count < 2)
                continue;

            // Rank first; the source id only breaks a tie, so the choice never depends on scan order.
            var ordered = group
                .OrderBy(r => SourceRank.Of(r.Item))
                .ThenBy(r => r.Item.SourceId, StringComparer.Ordinal)
                .ToList();

            partners[ordered[0]] = ordered.Skip(1).ToList();

            foreach (var loser in ordered.Skip(1))
                _mergedAway.Add(loser);
        }

        // Set once per row after the groups are known: clearing every row first and refilling the winners defeats SetAlternateSources' "unchanged, stay silent" check and every merged row would notify on each keystroke.
        foreach (var row in Updates)
            row.SetAlternateSources(partners.GetValueOrDefault(row) ?? []);
    }

    /// <summary>Takes a row out of the visible set so the next <see cref="SyncVisible"/> adds it at its sorted place. <c>IsIgnored</c> is a sort key but the view does not sort live, and the diff otherwise leaves a still-visible row where it is.</summary>
    private void ReseatInVisible(UpdateRowViewModel row)
    {
        if (_visibleSet.Remove(row))
            _visible.Remove(row);
    }

    /// <summary>Brings the visible set in line with the filters, touching only rows whose visibility changed. Removals go first so a departing row never briefly shares the table with its replacement; each Add lands at its sorted position because the view owns the ordering.</summary>
    private void SyncVisible()
    {
        var known = new HashSet<UpdateRowViewModel>(Updates);

        for (var i = _visible.Count - 1; i >= 0; i--)
        {
            var row = _visible[i];
            if (known.Contains(row) && ComputeVisible(row))
                continue;

            _visible.RemoveAt(i);
            _visibleSet.Remove(row);
        }

        foreach (var row in Updates)
        {
            if (!ComputeVisible(row) || !_visibleSet.Add(row))
                continue;

            _visible.Add(row);
        }
    }

    /// <summary>One tick for a whole category: selects every installable row in the group, or clears them all when none is left to select (the second click).</summary>
    [RelayCommand]
    private void SelectCategory(object? parameter)
    {
        if (parameter is not System.Windows.Data.CollectionViewGroup group)
            return;

        var rows = group.Items.OfType<UpdateRowViewModel>().Where(r => r.CanInstall).ToList();
        if (rows.Count == 0)
            return;

        SetSelected(rows, rows.Any(r => !r.IsSelected));
        RefreshSelectionState();
    }

    /// <summary>Ticks or clears many rows with the selection refresh held back, so a bulk change costs the caller's one pass instead of one per row.</summary>
    private void SetSelected(IEnumerable<UpdateRowViewModel> rows, bool selected)
    {
        _suppressSelectionRefresh = true;
        try
        {
            foreach (var row in rows)
                row.IsSelected = selected;
        }
        finally
        {
            _suppressSelectionRefresh = false;
        }
    }

    [RelayCommand]
    private void SelectAll()
    {
        // Tier C rows have nothing to install, and "all" means all that is on screen: read from VisibleRows, not Updates, or a search would also tick every hidden row.
        var installable = VisibleRows.Where(u => u.CanInstall).ToList();
        if (installable.Count == 0)
        {
            // The header checkbox is one-way: the click toggled it locally, only a change notification snaps it back to false.
            RefreshSelectionState();
            return;
        }

        SetSelected(installable, installable.Any(u => !u.IsSelected));
        RefreshSelectionState();
    }

}

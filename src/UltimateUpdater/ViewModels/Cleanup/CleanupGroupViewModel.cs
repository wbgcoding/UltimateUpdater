using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>One collapsible section of the cleanup dialog: a fixed, ordered subset of <see cref="CleanupViewModel.Items"/>, built once and never reshuffled. A view over the same <see cref="CleanupItemViewModel"/> instances the flat list owns; selecting a target changes nothing about how a run is sent.</summary>
public sealed partial class CleanupGroupViewModel : ObservableObject
{
    private readonly Func<Models.Settings.RegistryCleanupSettings>? _registrySettings;
    private readonly LoggingService? _logging;
    private readonly Func<CleanupItemViewModel, bool> _skipsForMissingAdmin;

    /// <param name="skipsForMissingAdmin">True for a row a run started now would skip for missing admin rights. The window's view model supplies it (it also knows about a running elevated helper); without one the group asks only whether this process is elevated.</param>
    public CleanupGroupViewModel(
        CleanupGroupKey key, IReadOnlyList<CleanupItemViewModel> items,
        Func<Models.Settings.RegistryCleanupSettings>? registrySettings = null, LoggingService? logging = null,
        Func<CleanupItemViewModel, bool>? skipsForMissingAdmin = null)
    {
        Key = key;
        Items = items;
        ItemsView = new System.Windows.Data.ListCollectionView(items.ToList());
        _registrySettings = registrySettings;
        _logging = logging;
        _skipsForMissingAdmin = skipsForMissingAdmin
            ?? (item => CleanupService.SkipsWithoutAdmin(item.Target, ElevationService.IsElevated));

        foreach (var item in items)
            item.PropertyChanged += OnItemPropertyChanged;

        BrowserTiles = Key == CleanupGroupKey.Browser ? BuildBrowserTiles(items) : [];
    }

    public CleanupGroupKey Key { get; }

    /// <summary>The Browser section's one tile per installed browser, each holding that browser's data rows as sub-rows. Empty for every other section, and for a Browser section with a row that names no browser (the flat list then shows).</summary>
    public IReadOnlyList<CleanupBrowserTileViewModel> BrowserTiles { get; }

    /// <summary>The section shows tiles instead of one flat list.</summary>
    public bool HasBrowserTiles => BrowserTiles.Count > 0;

    /// <summary>The section shows the flat row list: every section but a Browser section that has tiles.</summary>
    public bool ShowsFlatItems => !HasBrowserTiles;

    private IReadOnlyList<CleanupBrowserTileViewModel> BuildBrowserTiles(IReadOnlyList<CleanupItemViewModel> items)
    {
        if (items.Count == 0 || items.Any(i => i.Target.Browser is null))
            return [];

        return items
            .GroupBy(i => i.Target.Browser!.Browser.Id)
            .Select(g => new CleanupBrowserTileViewModel(g.First().Target.Browser!.Browser, g.ToList(), _skipsForMissingAdmin))
            .ToList();
    }

    /// <summary>The tile that holds this row, null when the section shows no tiles.</summary>
    internal CleanupBrowserTileViewModel? TileOf(CleanupItemViewModel item) =>
        BrowserTiles.FirstOrDefault(t => t.Children.Contains(item));

    /// <summary>Tells every tile to re-read the brushes it resolved by hand, after a theme switch.</summary>
    public void RefreshThemeBrushes()
    {
        foreach (var tile in BrowserTiles)
            tile.RefreshThemeBrushes();
    }

    /// <summary>Whether the section's body is open. The header's expander is bound two-way to it, so the window's expand and collapse commands, the saved set and a click all end up in one place.</summary>
    [ObservableProperty]
    private bool isExpanded;

    /// <summary>False while the search or a chip hides every member: the section leaves the list with them. Set by the window's view model.</summary>
    [ObservableProperty]
    private bool isVisibleUnderFilter = true;

    /// <summary>Re-reads the section's visibility and the figures that count only the rows the filter shows. The custom tasks section stays while it has no rows and no search or chip is active, so its "Add task" button stays reachable.</summary>
    internal void RefreshFilter(bool filterActive = false)
    {
        IsVisibleUnderFilter = Items.Any(i => i.IsVisibleUnderFilter) || (KeepsWhenEmpty && !filterActive);
        RaiseHeaderState();
        OnPropertyChanged(nameof(ShowsBrowserWarning));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(SelectedBytes));
        OnPropertyChanged(nameof(ChosenSizeText));
        foreach (var tile in BrowserTiles)
            tile.RefreshFilter();
    }

    /// <summary>The window's "rescan just this category" command; the header's right-click menu runs it with this group as parameter.</summary>
    public System.Windows.Input.ICommand? RescanCommand { get; internal set; }

    public string RescanHeader => LocalizationService.Instance["CleanupRescanMenu"];

    public IReadOnlyList<CleanupItemViewModel> Items { get; private set; }

    /// <summary>What the section's list binds to: the same rows, in catalogue order or, with "areas by size", biggest first. It follows a row's size while the scan fills it in.</summary>
    public System.Windows.Data.ListCollectionView ItemsView { get; private set; }

    /// <summary>The custom tasks section is the one whose rows come and go while the window is open (tasks are added, edited and deleted), so it is the only one that swaps its members.</summary>
    internal void ReplaceItems(IReadOnlyList<CleanupItemViewModel> items)
    {
        foreach (var old in Items)
        {
            old.PropertyChanged -= OnItemPropertyChanged;
            old.PropertyChanged -= OnItemSizeChanged;
        }

        Items = items;
        ItemsView = new System.Windows.Data.ListCollectionView(items.ToList());
        foreach (var item in items)
        {
            item.PropertyChanged += OnItemPropertyChanged;
            if (_sortedBySize)
                item.PropertyChanged += OnItemSizeChanged;
        }

        if (_sortedBySize)
            ItemsView.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(CleanupItemViewModel.Bytes), System.ComponentModel.ListSortDirection.Descending));

        OnPropertyChanged(nameof(Items));
        OnPropertyChanged(nameof(ItemsView));
        OnPropertyChanged(nameof(ShowsEmptyHint));
        RaiseHeaderState();
        OnPropertyChanged(nameof(ShowsBrowserWarning));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(SelectedBytes));
        OnPropertyChanged(nameof(ChosenSizeText));
        OnPropertyChanged(nameof(SelectedRiskLevel));
        OnPropertyChanged(nameof(ShowsSelectedRisk));
        OnPropertyChanged(nameof(SelectedRiskHint));
        OnPropertyChanged(nameof(TotalBytes));
        OnPropertyChanged(nameof(TotalFiles));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(ShowsSize));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(FreedBytes));
        OnPropertyChanged(nameof(FreedText));
        OnPropertyChanged(nameof(ShowsFreed));
    }

    /// <summary>The section that holds the user's own cleanup tasks. It stays in the list without rows and carries the "Add task" button instead of a group checkbox.</summary>
    public bool KeepsWhenEmpty => Key == CleanupGroupKey.CustomTasks;

    /// <summary>The "Add task" row under the custom tasks header. Set by the window's view model.</summary>
    public System.Windows.Input.ICommand? AddTaskCommand { get; internal set; }

    public string AddTaskText => LocalizationService.Instance["CustomTaskAdd"];

    public string AddTaskTooltip => LocalizationService.Instance["CustomTaskAddTooltip"];

    /// <summary>One quiet sentence while no task exists yet.</summary>
    public bool ShowsEmptyHint => KeepsWhenEmpty && Items.Count == 0;

    public string EmptyHintText => LocalizationService.Instance["CustomTaskEmpty"];

    /// <summary>Orders the rows inside this section by size (largest first), or back to the catalogue order. A row that gets its size later moves then: the section re-sorts when a row's size changes while "by size" is on.</summary>
    internal void ApplyAreaSort(bool bySize)
    {
        if (bySize != _sortedBySize)
        {
            foreach (var item in Items)
            {
                if (bySize)
                    item.PropertyChanged += OnItemSizeChanged;
                else
                    item.PropertyChanged -= OnItemSizeChanged;
            }

            _sortedBySize = bySize;
        }

        using (ItemsView.DeferRefresh())
        {
            ItemsView.SortDescriptions.Clear();
            if (bySize)
                ItemsView.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(CleanupItemViewModel.Bytes), System.ComponentModel.ListSortDirection.Descending));
        }
    }

    private bool _sortedBySize;

    private void OnItemSizeChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CleanupItemViewModel.Bytes))
            ItemsView.Refresh();
    }

    public string Title => LocalizationService.Instance[CleanupGroups.TitleKey(Key)];

    public override string ToString() => Title;

    /// <summary>The one group whose rows report a count rather than bytes: every member is a <see cref="CleanupKind.RegistryCleanup"/> target.</summary>
    public bool IsRegistryGroup => Key == CleanupGroupKey.Registry;

    /// <summary>The maintenance and repair section frees no space, so its header says so under the title instead of a size.</summary>
    public bool ShowsNoSpaceHint => Key == CleanupGroupKey.SystemRepair;

    public string NoSpaceHintText => LocalizationService.Instance["CleanupGroupNoSpaceHint"];

    /// <summary>The browser section's header warns while a cookies or sessions row is ticked: ticking it logs the user out of websites. Shown beside the title so a collapsed section still says so.</summary>
    public bool ShowsBrowserWarning => Key == CleanupGroupKey.Browser
        && Items.Any(i => CleanupViewModel.IsInRunScope(i)
            && i.Target.Browser?.Kind is BrowserDataKind.Cookies or BrowserDataKind.Sessions);

    public string BrowserWarningText => LocalizationService.Instance["CleanupBrowserGroupWarning"];

    /// <summary>The registry group header's inline note: there is no switch for the backup, only a sentence saying where it goes. Read live from <see cref="Models.Settings.RegistryCleanupSettings"/>, since another window may change it.</summary>
    public string RegistryBackupNoteText => _registrySettings is { } settings
        ? string.Format(LocalizationService.Instance["CleanupRegistryBackupNote"],
            settings().BackupFolder, settings().RetentionCount)
        : string.Empty;

    /// <summary>Opens the registry backup folder in Explorer; a no-op, logged and swallowed, if nothing has been backed up yet.</summary>
    [RelayCommand]
    private void OpenRegistryBackupFolder()
    {
        if (_registrySettings is null || _logging is null)
            return;

        UriLauncher.LaunchDetached(_registrySettings().BackupFolder, _logging);
    }

    public long TotalBytes => Items.Sum(i => i.Bytes);

    public int TotalFiles => Items.Sum(i => i.Files);

    public string SizeText => IsRegistryGroup
        ? string.Format(LocalizationService.Instance[TotalFiles == 1 ? "CleanupRegistryEntryCountOne" : "CleanupRegistryEntryCount"], TotalFiles)
        : ByteSize.Format(TotalBytes);

    /// <summary>What the ticked members would free: the first half of <see cref="ChosenSizeText"/>. A row the run skips for missing admin rights adds nothing.</summary>
    public long SelectedBytes => Items.Where(i => CleanupViewModel.IsInRunScope(i) && !_skipsForMissingAdmin(i)).Sum(i => i.SelectedEntryBytes);

    /// <summary>The header's size cell: always "ticked / found", so the user sees what a run would free while choosing. Registry entries are counted and keep the plain text.</summary>
    public string ChosenSizeText => IsRegistryGroup
        ? SizeText
        : $"{ByteSize.Format(SelectedBytes)} / {ByteSize.Format(TotalBytes)}";

    /// <summary>False only when every member has nothing to report (system repair: DISM and sfc are both <see cref="CleanupItemViewModel.HasUnknownSize"/>): summing them gives zero and "0,0 B" would read as a measurement. A mixed group keeps showing the known sum.</summary>
    public bool ShowsSize => !Items.All(i => i.HasUnknownSize);

    /// <summary>What this section freed, shown in its header once the run is over. Set by the dialog when the phase changes: an ancestor binding to the window would not survive the render harness, which photographs this content detached from its Window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsFreed))]
    private bool runFinished;

    /// <summary>A section that freed nothing says nothing: "+0 B" would read as a result where there was none.</summary>
    public bool ShowsFreed => RunFinished && FreedBytes > 0;

    public long FreedBytes => Items.Sum(i => i.FreedBytes);

    public string FreedText => $"+{ByteSize.Format(FreedBytes)}";

    /// <summary>Members eligible for a group-wide toggle; scopes the header checkbox's tri-state and toggle. A drive optimisation row and a Risky row (red) are swept in only by ticking their own row.</summary>
    private int VisibleCount => Items.Count(i => IsEligibleForGroupToggle(i) && i.IsVisibleUnderFilter);

    /// <summary>Counted over the same eligible rows as <see cref="VisibleCount"/>, or the header would read "8 of 6".</summary>
    public int SelectedCount => Items.Count(i => IsEligibleForGroupToggle(i) && CleanupViewModel.IsInRunScope(i) && !_skipsForMissingAdmin(i));

    /// <summary>The rows the header checkbox acts on: eligible and not skipped for missing admin rights, so ticking them all ends in the checked state.</summary>
    private int TogglableCount => Items.Count(i => IsEligibleForGroupToggle(i) && i.IsVisibleUnderFilter && !_skipsForMissingAdmin(i));

    /// <summary>"3 of 5 areas selected". The custom tasks section counts every task and every tick: its rows are never part of a group-wide toggle, so the eligible-row count would read "0 of 0".</summary>
    public string SelectedCountText
    {
        get
        {
            var (selected, shown) = KeepsWhenEmpty
                ? (Items.Count(i => i.IsSelected), Items.Count(i => i.IsVisibleUnderFilter))
                : (SelectedCount, VisibleCount);
            return string.Format(LocalizationService.Instance[shown == 1 ? "CleanupSelectedCountOne" : "CleanupSelectedCount"], selected, shown);
        }
    }

    /// <summary>The worst level among the ticked rows and their ticked detail rows, Safe when nothing is ticked. Drives the dot beside the title, so a collapsed category still shows that something ticked inside it is not harmless.</summary>
    public CleanupRiskLevel SelectedRiskLevel =>
        Items.Aggregate(CleanupRiskLevel.Safe, (worst, item) => item.SelectedRiskLevel > worst ? item.SelectedRiskLevel : worst);

    /// <summary>Never true for Safe: the dot only warns, it does not vouch.</summary>
    public bool ShowsSelectedRisk => SelectedRiskLevel > CleanupRiskLevel.Safe;

    public string SelectedRiskHint => CleanupItemViewModel.SelectedRiskHint(SelectedRiskLevel);

    private static bool IsEligibleForGroupToggle(CleanupItemViewModel item) => CleanupHeadlessRules.AllowsBulkSelection(item.Target);

    /// <summary>A row that is ticked and will be part of a run but is not in <see cref="SelectedCount"/>: outside the group toggle (drive optimisation, restore points, a Risky row) or skipped for missing admin rights. With nothing else ticked the header must not read plain "off" while the confirmation lists such a row.</summary>
    private bool HasTickedRowOutsideTheCount => Items.Any(i =>
        CleanupViewModel.IsInRunScope(i) && !(IsEligibleForGroupToggle(i) && !_skipsForMissingAdmin(i)));

    /// <summary>Tri-state for the header checkbox, bound one-way; the toggle is <see cref="ToggleSelectionCommand"/>. Indeterminate also when only rows outside the count are ticked.</summary>
    public bool? IsSelected => SelectedCount switch
    {
        0 => HasTickedRowOutsideTheCount ? null : false,
        var selected when selected == TogglableCount => true,
        _ => null,
    };

    /// <summary>The header box has something to act on: a row it can tick or clear, or a ticked row outside the count that a click unticks. Without either the box is disabled.</summary>
    private bool CanToggleSelection() => TogglableCount > 0 || HasTickedRowOutsideTheCount;

    /// <summary>The header box's state and whether a click does anything are read again together.</summary>
    private void RaiseHeaderState()
    {
        OnPropertyChanged(nameof(IsSelected));
        ToggleSelectionCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Ticks every eligible row when fewer than all are selected, clears them when all are, so one click always resolves to a definite state. A drive optimisation row and a Risky row are left as they were. A group with no row the box can tick, whose only ticked rows are outside the count (indeterminate), clears those rows instead, so the box can always be cleared.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleSelection))]
    private void ToggleSelection()
    {
        var eligible = Items.Where(i => IsEligibleForGroupToggle(i) && i.IsVisibleUnderFilter && !_skipsForMissingAdmin(i)).ToList();
        if (eligible.Count == 0)
        {
            foreach (var item in Items.Where(i => CleanupViewModel.IsInRunScope(i)).ToList())
                item.IsSelected = false;

            return;
        }

        var turnOn = eligible.Count(i => i.IsSelected) != eligible.Count;
        foreach (var item in eligible)
            item.IsSelected = turnOn;
    }

    /// <summary>True only once every row has finished measuring and found nothing; never while scanning, and never for a group with an unknown-size target (Disk Cleanup, repair), which has nothing to report, not nothing found.</summary>
    public bool IsEmpty => Items.All(i => !i.IsScanning && !i.IsWaiting && !i.IsAdminUnmeasured && !i.HasUnknownSize && !i.ShowsSize
                                          && !(i.IsDriverCleanup && i.Files > 0));

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CleanupItemViewModel.IsSelected):
                RaiseHeaderState();
                OnPropertyChanged(nameof(ShowsBrowserWarning));
                OnPropertyChanged(nameof(SelectedCount));
                OnPropertyChanged(nameof(SelectedCountText));
                OnPropertyChanged(nameof(ChosenSizeText));
                break;
            case nameof(CleanupItemViewModel.SelectedEntryBytes):
                OnPropertyChanged(nameof(SelectedBytes));
                OnPropertyChanged(nameof(ChosenSizeText));
                break;
            case nameof(CleanupItemViewModel.SelectedRiskLevel):
                OnPropertyChanged(nameof(SelectedRiskLevel));
                OnPropertyChanged(nameof(ShowsSelectedRisk));
                OnPropertyChanged(nameof(SelectedRiskHint));
                break;
            case nameof(CleanupItemViewModel.Bytes):
            case nameof(CleanupItemViewModel.Files):
                OnPropertyChanged(nameof(TotalBytes));
                OnPropertyChanged(nameof(TotalFiles));
                OnPropertyChanged(nameof(SizeText));
                OnPropertyChanged(nameof(ChosenSizeText));
                OnPropertyChanged(nameof(IsEmpty));
                break;
            case nameof(CleanupItemViewModel.IsScanning):
            case nameof(CleanupItemViewModel.IsWaiting):
                OnPropertyChanged(nameof(IsEmpty));
                break;
            case nameof(CleanupItemViewModel.HasUnknownSize):
                OnPropertyChanged(nameof(ShowsSize));
                OnPropertyChanged(nameof(IsEmpty));
                break;
            case nameof(CleanupItemViewModel.FreedBytes):
                OnPropertyChanged(nameof(FreedBytes));
                OnPropertyChanged(nameof(FreedText));
                OnPropertyChanged(nameof(ShowsFreed));
                break;
        }
    }

    /// <summary>Admin rights appeared or went away, which changes which rows a run would skip, so the figures that leave those rows out are read again.</summary>
    public void RefreshAdminDependentTotals()
    {
        RaiseHeaderState();
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(SelectedBytes));
        OnPropertyChanged(nameof(ChosenSizeText));
        foreach (var tile in BrowserTiles)
            tile.RefreshAdminDependentTotals();
    }

    public void RefreshLocalizedText()
    {
        foreach (var tile in BrowserTiles)
            tile.RefreshLocalizedText();

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(RescanHeader));
        OnPropertyChanged(nameof(SelectedRiskHint));
        OnPropertyChanged(nameof(SelectedCountText));
        OnPropertyChanged(nameof(SizeText));
        OnPropertyChanged(nameof(ChosenSizeText));
        OnPropertyChanged(nameof(FreedText));
        OnPropertyChanged(nameof(RegistryBackupNoteText));
        OnPropertyChanged(nameof(NoSpaceHintText));
        OnPropertyChanged(nameof(BrowserWarningText));
        OnPropertyChanged(nameof(AddTaskText));
        OnPropertyChanged(nameof(AddTaskTooltip));
        OnPropertyChanged(nameof(EmptyHintText));
    }
}

using System.Windows.Media;
using Brush = System.Windows.Media.Brush;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Branding;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>
/// One installed browser as a tile of the Browser section: its brand mark, name, the summed size of its data rows and a
/// tri-state box, with the rows themselves (cache, history, cookies, ...) as its sub-rows. A view over the same
/// <see cref="CleanupItemViewModel"/> instances the flat list owns, so a tick, a size or a run state is only ever kept in
/// one place. The tile's box ticks the harmless sub-rows only (the caches); a row that removes something the user keeps is
/// ticked on its own row, as in the group header.
/// </summary>
public sealed partial class CleanupBrowserTileViewModel : ObservableObject
{
    private readonly Func<CleanupItemViewModel, bool> _skipsForMissingAdmin;
    private readonly BrandMark? _brandMark;

    public CleanupBrowserTileViewModel(
        InstalledBrowser browser, IReadOnlyList<CleanupItemViewModel> children,
        Func<CleanupItemViewModel, bool>? skipsForMissingAdmin = null)
    {
        Browser = browser;
        Children = children;
        ChildrenView = new System.Windows.Data.ListCollectionView(children.ToList());
        _skipsForMissingAdmin = skipsForMissingAdmin
            ?? (item => CleanupService.SkipsWithoutAdmin(item.Target, ElevationService.IsElevated));
        _brandMark = BrandIcons.ForBrowser(browser.Id);

        foreach (var child in children)
            child.PropertyChanged += OnChildPropertyChanged;
    }

    public InstalledBrowser Browser { get; }

    public string Id => Browser.Id;

    public string Name => Browser.DisplayName;

    public IReadOnlyList<CleanupItemViewModel> Children { get; }

    /// <summary>What the tile's body list binds to: the sub-rows in catalogue order.</summary>
    public System.Windows.Data.ListCollectionView ChildrenView { get; }

    /// <summary>Whether the sub-rows show. Closed by default, so a section with several browsers stays short; opened by a run that reaches one of its rows, and by a click on a "largest areas" entry.</summary>
    [ObservableProperty]
    private bool isExpanded;

    /// <summary>False while the search or a chip hides every sub-row.</summary>
    [ObservableProperty]
    private bool isVisibleUnderFilter = true;

    internal void RefreshFilter()
    {
        IsVisibleUnderFilter = Children.Any(i => i.IsVisibleUnderFilter);
        RaiseTickState();
    }

    /// <summary>True for a sub-row the tile's box may tick: only the harmless caches, never a row that removes personal data.</summary>
    private static bool IsEligible(CleanupItemViewModel item) => CleanupHeadlessRules.AllowsBulkSelection(item.Target);

    private IEnumerable<CleanupItemViewModel> TickableRows() =>
        Children.Where(i => IsEligible(i) && i.IsVisibleUnderFilter && !_skipsForMissingAdmin(i));

    private IEnumerable<CleanupItemViewModel> RowsInScope() => Children.Where(CleanupViewModel.IsInRunScope);

    /// <summary>Tri-state, bound one-way (the click is <see cref="ToggleSelectionCommand"/>, so a click never lands on the in-between state). On only while every harmless sub-row is ticked and nothing else is; off with nothing ticked; in between otherwise, so a ticked cookies row is never hidden behind a plain check.</summary>
    public bool? IsSelected
    {
        get
        {
            var inScope = RowsInScope().ToList();
            if (inScope.Count == 0)
                return false;

            var tickable = TickableRows().ToList();
            return tickable.Count > 0 && inScope.Count == tickable.Count && tickable.All(inScope.Contains) ? true : null;
        }
    }

    private bool CanToggleSelection() => TickableRows().Any() || RowsInScope().Any();

    /// <summary>Ticks the harmless sub-rows when they are not all ticked; otherwise clears every ticked sub-row, personal ones too, so one click can always take the box back to empty.</summary>
    [RelayCommand(CanExecute = nameof(CanToggleSelection))]
    private void ToggleSelection()
    {
        var tickable = TickableRows().ToList();
        if (tickable.Count > 0 && tickable.Any(i => !i.IsSelected))
        {
            foreach (var item in tickable)
                item.IsSelected = true;

            return;
        }

        foreach (var item in Children.Where(i => i.IsSelected).ToList())
            item.IsSelected = false;
    }

    /// <summary>Everything the browser has to clean, summed over its sub-rows.</summary>
    public long TotalBytes => Children.Sum(i => i.Bytes);

    /// <summary>What a run started now would free from this browser.</summary>
    public long SelectedBytes => Children.Where(i => CleanupViewModel.IsInRunScope(i) && !_skipsForMissingAdmin(i)).Sum(i => i.SelectedEntryBytes);

    public string ChosenSizeText => $"{ByteSize.Format(SelectedBytes)} / {ByteSize.Format(TotalBytes)}";

    /// <summary>False while every sub-row still has nothing to report, so "0,0 B" never reads as a measurement.</summary>
    public bool ShowsSize => !Children.All(i => i.HasUnknownSize);

    /// <summary>The worst level among the ticked sub-rows, Safe when none is ticked. Drives the dot beside the name.</summary>
    public CleanupRiskLevel SelectedRiskLevel =>
        Children.Aggregate(CleanupRiskLevel.Safe, (worst, item) => item.SelectedRiskLevel > worst ? item.SelectedRiskLevel : worst);

    public bool ShowsSelectedRisk => SelectedRiskLevel > CleanupRiskLevel.Safe;

    public string SelectedRiskHint => CleanupItemViewModel.SelectedRiskHint(SelectedRiskLevel);

    /// <summary>Every sub-row finished measuring and found nothing. Dims the tile, like an empty section.</summary>
    public bool IsEmpty => Children.All(i => !i.IsScanning && !i.IsWaiting && !i.IsAdminUnmeasured && !i.HasUnknownSize && !i.ShowsSize);

    /// <summary>The brand's mark, null for a browser without a bundled one (the tile then shows a globe).</summary>
    public Geometry? BrandGeometry => _brandMark?.Geometry;

    public bool UsesBrandMark => _brandMark is not null;

    /// <summary>The mark in its brand colour, resolved by hand: <see cref="RefreshThemeBrushes"/> re-raises it on a theme switch.</summary>
    public Brush BrandBrush => BrandMarkPainter.Paint(_brandMark).Mark;

    /// <summary>The faint wash behind the mark.</summary>
    public Brush TileBackground => BrandMarkPainter.Paint(_brandMark).Tile;

    public void RefreshThemeBrushes()
    {
        OnPropertyChanged(nameof(BrandBrush));
        OnPropertyChanged(nameof(TileBackground));
    }

    /// <summary>The window's language changed.</summary>
    public void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(ChosenSizeText));
        OnPropertyChanged(nameof(SelectedRiskHint));
    }

    /// <summary>Admin rights appeared or went away; the figures that leave skipped rows out are read again.</summary>
    public void RefreshAdminDependentTotals() => RaiseTickState();

    private void RaiseTickState()
    {
        OnPropertyChanged(nameof(IsSelected));
        ToggleSelectionCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SelectedBytes));
        OnPropertyChanged(nameof(ChosenSizeText));
    }

    private void OnChildPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CleanupItemViewModel.IsSelected):
                RaiseTickState();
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
                OnPropertyChanged(nameof(TotalBytes));
                OnPropertyChanged(nameof(ChosenSizeText));
                OnPropertyChanged(nameof(IsEmpty));
                break;
            case nameof(CleanupItemViewModel.IsScanning):
                OnPropertyChanged(nameof(IsEmpty));
                break;
            case nameof(CleanupItemViewModel.IsWaiting):
                OnPropertyChanged(nameof(IsEmpty));
                OpenForRun(sender);
                break;
            case nameof(CleanupItemViewModel.IsCleaning):
            case nameof(CleanupItemViewModel.ShowsRunNote):
                OpenForRun(sender);
                break;
            case nameof(CleanupItemViewModel.HasUnknownSize):
                OnPropertyChanged(nameof(ShowsSize));
                OnPropertyChanged(nameof(IsEmpty));
                break;
        }
    }

    /// <summary>A run reaching one of the sub-rows (working, queued, or skipped with a note) opens the tile, so the progress and the reason are not hidden behind a closed tile.</summary>
    private void OpenForRun(object? sender)
    {
        if (sender is CleanupItemViewModel { IsCleaning: true } or CleanupItemViewModel { IsWaiting: true } or CleanupItemViewModel { ShowsRunNote: true })
            IsExpanded = true;
    }
}

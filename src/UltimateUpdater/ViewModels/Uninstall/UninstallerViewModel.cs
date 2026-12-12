using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Main;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>
/// Backs the uninstaller window: one table per kind of entry (the tabs), a search box, a filter for entries that cannot
/// be removed, sortable columns and a tick per row, the selection rules (<see cref="UninstallerViewModel"/>.Selection)
/// and the run (<c>.Run</c>). Like the cleanup window's, it outlives its window: closing the window mid-run keeps the
/// run going and reopening picks it back up.
/// </summary>
public sealed partial class UninstallerViewModel : ObservableObject
{
    private readonly IUninstallerBackend _backend;
    private readonly LoggingService _logging;
    private List<UninstallRowViewModel> _all = [];
    private List<UninstallRowViewModel> _matching = [];
    private CancellationTokenSource? _loadCts;

    public UninstallerViewModel(IUninstallerBackend backend, LoggingService logging)
        : this(backend, logging, null)
    {
    }

    internal UninstallerViewModel(IUninstallerBackend backend, LoggingService logging, SettingsService? settings)
    {
        _backend = backend;
        _logging = logging;
        LeftoverDiscovery = (now, token) => AppDataLeftoverDiscovery.DiscoverCandidates(now, logging, token);
        Sections =
        [
            new(UninstallSection.Programs, "UninstallerSectionPrograms"),
            new(UninstallSection.Packages, "UninstallerSectionPackages"),
            new(UninstallSection.Drivers, "UninstallerSectionDrivers"),
            new(UninstallSection.Updates, "UninstallerSectionUpdates"),
        ];

        foreach (var section in Sections)
            section.Activated = picked => ActiveSection = picked;

        activeSection = Sections[0];
        activeSection.IsActive = true;
        Settings = settings;
        LoadTableState();
        backend.ElevationPromptChanged += OnElevationPromptChanged;
    }

    public LocalizationService Loc => LocalizationService.Instance;

    internal LoggingService Logging => _logging;

    public ObservableCollection<UninstallSectionViewModel> Sections { get; }

    /// <summary>The tab on show; the table lists its rows.</summary>
    [ObservableProperty]
    private UninstallSectionViewModel activeSection;

    partial void OnActiveSectionChanged(UninstallSectionViewModel? oldValue, UninstallSectionViewModel newValue)
    {
        foreach (var section in Sections)
            section.IsActive = ReferenceEquals(section, newValue);

        CountUnavailable();
        RaiseTableState();
        UpdateSelectionState();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsLoadingText), nameof(StatusText), nameof(HasStatusText))]
    private bool isLoading;

    partial void OnIsLoadingChanged(bool value)
    {
        RaiseTableState();
        UpdateSelectionState();
    }

    /// <summary>When the rows on show were read, while they come from the saved listing and the real read is still running; null otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewNote), nameof(HasPreviewNote), nameof(ShowsLoadingText), nameof(StatusText), nameof(HasStatusText))]
    private DateTimeOffset? previewSavedAt;

    /// <summary>"As of ..., updating": the status over rows taken from the saved listing.</summary>
    public string PreviewNote => PreviewSavedAt is { } at
        ? string.Format(Loc["UninstallerPreviewNote"], at.LocalDateTime.ToString("g", System.Globalization.CultureInfo.CurrentCulture))
        : string.Empty;

    public bool HasPreviewNote => PreviewSavedAt is not null;

    /// <summary>The big "Loading" line in the empty table: while a read runs and no saved rows are on show instead.</summary>
    public bool ShowsLoadingText => IsLoading && _all.Count == 0;

    /// <summary>The status line over the table while a read runs: the saved listing's age, or that the list is being read.</summary>
    public string StatusText => ListNote.Length > 0 ? ListNote : !IsLoading ? string.Empty : HasPreviewNote ? PreviewNote : Loc["UninstallerLoading"];

    public bool HasStatusText => StatusText.Length > 0;

    [ObservableProperty]
    private string searchText = string.Empty;

    /// <summary>The column the table is sorted by: name, publisher, version, size, installed or risk.</summary>
    [ObservableProperty]
    private string sortColumn = "name";

    [ObservableProperty]
    private bool sortDescending;

    private bool _hideUnavailableLocal = true;

    /// <summary>
    /// Hides the rows that cannot be removed here (this app, a driver a device uses, an entry without any way to remove
    /// it). On by default; kept in the settings. A row that is part of a run stays visible either way.
    /// </summary>
    public bool HideUnavailable
    {
        get => Settings?.Current.UninstallerHideUnavailable ?? _hideUnavailableLocal;
        set
        {
            if (HideUnavailable == value)
                return;

            if (Settings is { } settings)
            {
                settings.Current.UninstallerHideUnavailable = value;
                settings.SaveDeferred();
            }
            else
            {
                _hideUnavailableLocal = value;
            }

            OnPropertyChanged();
            Refresh();
        }
    }

    private bool _hideGamesLocal;

    /// <summary>
    /// Hides the games (launcher entries and Store games). Off by default; kept in the settings. A game that is ticked or part
    /// of a run stays visible either way.
    /// </summary>
    public bool HideGames
    {
        get => Settings?.Current.UninstallerHideGames ?? _hideGamesLocal;
        set
        {
            if (HideGames == value)
                return;

            if (Settings is { } settings)
            {
                settings.Current.UninstallerHideGames = value;
                settings.SaveDeferred();
            }
            else
            {
                _hideGamesLocal = value;
            }

            OnPropertyChanged();
            Refresh();
        }
    }

    /// <summary>The games filter's label, with the number of games of the active tab that match the search.</summary>
    public string HideGamesText => string.Format(Loc["UninstallerHideGames"], GamesInActiveTab);

    /// <summary>Games of the active tab that match the search, shown or not.</summary>
    private int GamesInActiveTab { get; set; }

    /// <summary>How many rows of the active tab match the search but stay hidden because they cannot be removed.</summary>
    public int HiddenUnavailableCount { get; private set; }

    /// <summary>The filter switch's label, with the number of rows it hides (or would hide) in this tab.</summary>
    public string HideUnavailableText => string.Format(Loc["UninstallerHideUnavailable"], UnavailableInActiveTab);

    /// <summary>Rows of the active tab that match the search and cannot be removed, shown or not.</summary>
    private int UnavailableInActiveTab { get; set; }

    /// <summary>Every row that exists, searched or not.</summary>
    public IReadOnlyList<UninstallRowViewModel> AllRows => _all;

    /// <summary>The rows the search and the filter let through, across all tabs.</summary>
    public int VisibleCount => Sections.Sum(section => section.Rows.Count);

    /// <summary>The empty-table block: the active tab shows no row and no read is filling a table that has none yet.</summary>
    public bool ShowsEmptyText => !ShowsLoadingText && ActiveSection.Rows.Count == 0;

    /// <summary>True when the last list read threw: the empty table then says so instead of claiming the machine has nothing installed (the toolbar's reload button and F5 try again).</summary>
    public bool LoadFailed => _loadFailed;

    private bool _loadFailed;

    /// <summary>Whether filters hide all matching rows in the active tab.</summary>
    public bool EmptyBecauseFiltered => EmptyBecauseFilterCriteria || EmptyBecauseUnavailable;

    public bool EmptyBecauseUnavailable => !EmptyBecauseFilterCriteria && ActiveSection.Rows.Count == 0
                                          && HiddenUnavailableCount > 0 && SearchText.Trim().Length == 0;

    /// <summary>True when the active tab is empty only because "Hide games" hides its rows (everything the search leaves in the tab is a hidden game).</summary>
    public bool EmptyBecauseGamesHidden => _all.Count > 0 && ActiveSection.Rows.Count == 0 && OnlyHiddenGamesInActiveTab;

    private bool OnlyHiddenGamesInActiveTab { get; set; }

    public string EmptyText => Loc[
        _all.Count == 0 ? (_loadFailed ? "UninstallerLoadFailed" : "UninstallerEmpty")
        : EmptyBecauseFilterCriteria ? "EmptyStateFiltered"
        : EmptyBecauseGamesHidden ? "UninstallerOnlyGamesHidden"
        : EmptyBecauseUnavailable ? "UninstallerAllUnavailable"
        : "UninstallerNoMatch"];

    /// <summary>The short explanation under the empty line: what would fill the table, or how to get the rows back; none after a failed read (that line already says to reload).</summary>
    public string EmptyHint => _all.Count == 0
        ? (_loadFailed ? string.Empty : Loc["UninstallerEmptyHint"])
        : EmptyBecauseFiltered || EmptyBecauseGamesHidden ? string.Empty
        : OtherMatches.Count > 0 ? Loc["UninstallerNoMatchOtherTabs"] : Loc["UninstallerNoMatchHint"];

    public bool HasEmptyHint => EmptyHint.Length > 0;

    /// <summary>The other tabs that have rows for the current search, offered as buttons when the active one has none.</summary>
    public IReadOnlyList<UninstallSectionViewModel> OtherMatches =>
        _all.Count == 0 || ActiveSection.Rows.Count > 0
            ? []
            : Sections.Where(section => !ReferenceEquals(section, ActiveSection) && (section.HasRows || section.HiddenMatchCount > 0)).ToList();

    public bool HasOtherMatches => OtherMatches.Count > 0;

    /// <summary>Says which ticked entries a fresh read took out of the selection (gone, or no longer removable); empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectionNote))]
    private string selectionNote = string.Empty;

    public bool HasSelectionNote => SelectionNote.Length > 0;

    partial void OnSearchTextChanged(string value) => Refresh();

    /// <summary>Switches to a tab (the empty table's "matches in" buttons).</summary>
    [RelayCommand]
    private void ShowSection(UninstallSectionViewModel? section)
    {
        if (section is null)
            return;

        // A hidden system tab is offered by the search hint: the button turns the switch on, then goes there.
        if (section.IsSystemSection && section.HiddenMatchCount > 0)
            ShowSystemEntries = true;

        ActiveSection = section;
    }

    /// <summary>The empty table's button when the filter hides every row of the tab.</summary>
    [RelayCommand]
    private void ShowUnavailable() => HideUnavailable = false;

    /// <summary>The empty table's button when "Hide games" hides every row of the tab.</summary>
    [RelayCommand]
    private void ShowGames() => HideGames = false;

    /// <summary>Reads the machine's installed entries on a background thread and brings the table to them. A second call replaces the first.</summary>
    public async Task LoadAsync()
    {
        var timer = Stopwatch.StartNew();
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        IsLoading = true;
        SelectionNote = string.Empty;
        try
        {
            var listings = await _backend.ListAsync(cts.Token);
            if (cts.IsCancellationRequested)
                return;

            _loadFailed = false;
            if (_all.Count == 0)
                SetListings(listings);
            else
                MergeListings(listings);

            LogFreshListConfirmed(timer);
            await SaveCacheAsync(listings);
        }
        catch (OperationCanceledException)
        {
            // replaced by a newer load or the window went away
        }
        catch (Exception ex)
        {
            _logging.Warn($"Uninstaller list failed: {ex.Message}");
            _loadFailed = true;
            SetListings([]);
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
                IsLoading = false;
        }
    }

    /// <summary>
    /// Fills the table when the window opens: the saved listing at once (already tickable, so the user can start
    /// choosing), then the cheap recheck that drops what is certainly gone, then the full read merged into the same rows.
    /// The uninstall button waits for that merge (<see cref="CanUninstall"/>): the recheck only proves a program is not
    /// gone, not that its plan and rating still hold, and a run always takes the plan of the full read. Without a saved
    /// listing it is a plain read. The full read saves the listing (the backend's part), so a window open writes it once.
    /// </summary>
    public async Task OpenAsync()
    {
        var timer = Stopwatch.StartNew();
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        IsLoading = true;
        try
        {
            if (_all.Count == 0 && await _backend.LoadCacheAsync(cts.Token) is { Listings.Count: > 0 } cached)
            {
                if (cts.IsCancellationRequested)
                    return;

                ShowPreview(cached, timer);
                var kept = await _backend.RecheckAsync(cached.Listings, cts.Token);
                if (cts.IsCancellationRequested)
                    return;

                ConfirmPreview(kept);
            }

            var listings = await _backend.ListForOpenAsync(cts.Token);
            if (cts.IsCancellationRequested)
                return;

            _loadFailed = false;
            if (_all.Count == 0 && PreviewSavedAt is null)
                SetListings(listings);
            else
                MergeListings(listings);

            PreviewSavedAt = null;
            LogFreshListConfirmed(timer);
        }
        catch (OperationCanceledException)
        {
            // replaced by a newer load or the window went away
        }
        catch (Exception ex)
        {
            _logging.Warn($"Uninstaller list failed: {ex.Message}");

            // Saved rows were never confirmed by a full read, so they are not left on show (ticked, but never
            // removable): the table says the read failed, like a window without a saved listing.
            if (_all.Count == 0 || _all.Any(row => !row.IsVerified))
            {
                _loadFailed = true;
                SetListings([]);
            }

            PreviewSavedAt = null;
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                PreviewSavedAt = null;
                IsLoading = false;
            }
        }
    }

    /// <summary>Shows the saved rows; they can be ticked at once, the run waits for the full read.</summary>
    private void ShowPreview(UninstallCachedListing cached, Stopwatch timer)
    {
        _all = cached.Listings.Select(listing => NewRow(listing).AsUnverified()).ToList();
        PreviewSavedAt = cached.SavedAt;
        _logging.Info($"uninstaller preview: {_all.Count} rows from cache");
        Refresh();
        UpdateSelectionState();
        _logging.Info($"Uninstaller: list from the saved copy shown after {timer.ElapsedMilliseconds} ms");
        ResolveIcons();
    }

    private void LogFreshListConfirmed(Stopwatch timer)
    {
        if (_pendingMerge is null)
            _logging.Info($"Uninstaller: fresh list confirmed after {timer.ElapsedMilliseconds} ms");
    }

    /// <summary>The recheck's verdict: rows it no longer lists vanish (a tick on them with them).</summary>
    private void ConfirmPreview(IReadOnlyList<UninstallListing> kept)
    {
        var keptKeys = kept.Select(listing => listing.Entry.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dropped = _all.Where(row => !keptKeys.Contains(row.Entry.Key)).ToList();
        _all = _all.Where(row => keptKeys.Contains(row.Entry.Key)).ToList();
        NoteDroppedTicks(dropped.Where(row => row.IsSelected).ToList());
        Refresh();
        UpdateSelectionState();
    }

    /// <summary>
    /// Brings the table to a fresh full read without replacing it: a row whose key is still there keeps its object
    /// (tick, place in the list) and takes the new data, a new key adds a row, a key that vanished removes its row.
    /// A ticked row that vanished or can no longer be removed loses its tick, and the note under the table names it.
    /// Not done while a run or a leftover step is working, whose rows (including the removed ones the summary counts)
    /// must stay as they are: the read is kept and merged when the work ends.
    /// </summary>
    internal void MergeListings(IReadOnlyList<UninstallListing> listings)
    {
        if (IsBusy)
        {
            _logging.Info("uninstaller: fresh read waits for the end of the run");
            _pendingMerge = listings;
            return;
        }

        _pendingMerge = null;

        var ticked = _all.Where(row => row.IsSelected).ToList();
        var existing = new Dictionary<string, UninstallRowViewModel>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _all)
            existing.TryAdd(row.Entry.Key, row);

        var used = new HashSet<UninstallRowViewModel>(ReferenceEqualityComparer.Instance);
        var merged = new List<UninstallRowViewModel>(listings.Count);
        foreach (var listing in listings)
        {
            if (existing.TryGetValue(listing.Entry.Key, out var row) && used.Add(row))
            {
                row.Update(listing);
                row.MarkVerified();
                merged.Add(row);
            }
            else
            {
                merged.Add(NewRow(listing));
            }
        }

        _all = merged;
        foreach (var gone in ticked.Where(row => !used.Contains(row)))
            gone.IsSelected = false;

        NoteDroppedTicks(ticked.Where(row => !row.IsSelected).ToList());
        Refresh();
        UpdateSelectionState();
        ResolveIcons();
        RefreshSuggestions();
        OnPropertyChanged(nameof(SummaryText));
    }

    /// <summary>The newest fresh read that arrived while the window was busy; merged when the work ends.</summary>
    private IReadOnlyList<UninstallListing>? _pendingMerge;

    /// <summary>Names the entries a read took out of the selection; nothing to name leaves an earlier note alone.</summary>
    private void NoteDroppedTicks(IReadOnlyList<UninstallRowViewModel> dropped)
    {
        if (dropped.Count == 0)
            return;

        _logging.Info($"uninstaller: {dropped.Count} ticked rows dropped by the fresh read");
        SelectionNote = string.Format(Loc["UninstallerSelectionDropped"], string.Join(", ", dropped.Select(row => row.Name)));
    }

    /// <summary>Saves the entries as the listing of the last full read; a failure is the backend's to log, never ours to show.</summary>
    private async Task SaveCacheAsync(IEnumerable<UninstallListing> listings)
    {
        try
        {
            await _backend.SaveCacheAsync([.. listings.Select(listing => listing.Entry)]);
        }
        catch (Exception ex)
        {
            _logging.Warn($"Uninstaller: saving the listing failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private Task Reload() => IsBusy ? Task.CompletedTask : LoadAsync();

    /// <summary>Replaces the table's content. Ticks do not survive: the rows are new.</summary>
    internal void SetListings(IReadOnlyList<UninstallListing> listings)
    {
        _all = listings.Select(listing => NewRow(listing)).ToList();
        Refresh();
        UpdateSelectionState();
        ResolveIcons();
        RefreshSuggestions();
    }

    internal static UninstallSection SectionOf(UninstallRowViewModel row) => row.Entry.Kind switch
    {
        UninstallEntryKind.Package => UninstallSection.Packages,
        UninstallEntryKind.Driver => UninstallSection.Drivers,
        UninstallEntryKind.WindowsUpdate => UninstallSection.Updates,
        _ => UninstallSection.Programs,
    };

    private bool FilteredOut(UninstallRowViewModel row, DateOnly today) =>
        row.State == UninstallRowState.Idle && !row.IsSelected && (IsSystemHidden(row) || HiddenByFilters(row, today));

    /// <summary>The filters other than the system switch: unavailable, games and the filter menu's criteria.</summary>
    private bool HiddenByFilters(UninstallRowViewModel row, DateOnly today) =>
        (HideUnavailable && !row.Selectable) || (HideGames && row.Entry.IsGame) || !Filter.Passes(row, today, SuggestedKeys);

    /// <summary>A game that only the games filter keeps out: showing games would bring it back.</summary>
    private bool IsHiddenByGamesFilterOnly(UninstallRowViewModel row) =>
        HideGames && row.Entry.IsGame && !row.IsSelected && row.State == UninstallRowState.Idle
        && !(HideUnavailable && !row.Selectable);

    /// <summary>Applies the search, the filter and the sort to every tab, and moves off a tab that no longer has entries.</summary>
    internal void Refresh()
    {
        var query = SearchText.Trim();
        var matching = _matching = _all.Where(row => Matches(row, query)).ToList();
        var today = FilterToday;
        var visible = matching.Where(row => !FilteredOut(row, today)).ToList();
        MarkSharedNames(visible);

        foreach (var section in Sections)
        {
            section.SetSystemVisible(Filter.ShowSystemEntries);
            section.SetTotalCount(_all.Count(row => SectionOf(row) == section.Kind));
            section.Replace(Sort(visible.Where(row => SectionOf(row) == section.Kind)));
            section.SetHiddenMatchCount(CountHiddenSystemMatches(section, matching, query, today));
        }

        CountUnavailable();
        if (!ActiveSection.IsVisible && Sections.FirstOrDefault(section => section.IsVisible) is { } first)
            ActiveSection = first;

        RaiseTableState();
    }

    /// <summary>Counts the rows of the active tab that match the search and cannot be removed, and how many of them the filter hides.</summary>
    private void CountUnavailable()
    {
        var inTab = _matching.Where(row => SectionOf(row) == ActiveSection.Kind).ToList();
        UnavailableInActiveTab = inTab.Count(row => !row.Selectable && row.State == UninstallRowState.Idle);
        GamesInActiveTab = inTab.Count(row => row.Entry.IsGame);
        HiddenUnavailableCount = HideUnavailable ? UnavailableInActiveTab : 0;
        var today = FilterToday;
        EmptyBecauseFilterCriteria = ActiveSection.Rows.Count == 0 && inTab.Any(row => IsExcludedByFilter(row, today));
        OnlyHiddenGamesInActiveTab = !EmptyBecauseFilterCriteria && HideGames && inTab.Count > 0 && inTab.All(IsHiddenByGamesFilterOnly);
    }

    private void RaiseTableState()
    {
        OnPropertyChanged(nameof(VisibleCount));
        OnPropertyChanged(nameof(ShowsLoadingText));
        OnPropertyChanged(nameof(ShowsEmptyText));
        OnPropertyChanged(nameof(EmptyBecauseFiltered));
        OnPropertyChanged(nameof(EmptyBecauseUnavailable));
        OnPropertyChanged(nameof(EmptyBecauseFilterCriteria));
        OnPropertyChanged(nameof(FilterActiveCount));
        OnPropertyChanged(nameof(HasActiveFilters));
        OnPropertyChanged(nameof(FilterActiveTip));
        ClearFilterCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(EmptyBecauseGamesHidden));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(EmptyHint));
        OnPropertyChanged(nameof(HasEmptyHint));
        OnPropertyChanged(nameof(OtherMatches));
        OnPropertyChanged(nameof(HasOtherMatches));
        OnPropertyChanged(nameof(HiddenUnavailableCount));
        OnPropertyChanged(nameof(HideUnavailableText));
        OnPropertyChanged(nameof(HideGamesText));
        OnPropertyChanged(nameof(ShowSystemEntries));
        OnPropertyChanged(nameof(ShowSystemEntriesText));
        OnPropertyChanged(nameof(HeaderCheckState));
        OnPropertyChanged(nameof(CanUseHeaderCheck));
        OnPropertyChanged(nameof(ShowsSuggestedNote));
    }

    /// <summary>Tells every row whether another visible row has its name, so look-alike entries always show where they come from.</summary>
    private void MarkSharedNames(List<UninstallRowViewModel> visible)
    {
        var shared = visible.GroupBy(row => row.Name.Trim(), StringComparer.CurrentCultureIgnoreCase)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group)
            .ToHashSet();

        foreach (var row in _all)
            row.SetSharesNameWithVisibleRow(shared.Contains(row));
    }

    private static bool Matches(UninstallRowViewModel row, string query) =>
        UpdateFilter.MatchesQuery(query, row.Name, row.Entry.WingetId ?? string.Empty, null, row.Publisher)
        || MatchesFolderOrCommand(row.Entry, query);

    [RelayCommand]
    private void SortBy(string? column)
    {
        if (column is null || !IsSortColumn(column))
            return;

        if (column == SortColumn)
            SortDescending = !SortDescending;
        else
        {
            SortColumn = column;
            SortDescending = column is "size" or "installed" or "risk";   // biggest, newest, riskiest first; text A to Z
        }

        Refresh();
        SaveTableState();
    }

    /// <summary>
    /// The rows in the chosen order. A missing value (no size, no date, no publisher) sorts last in both
    /// directions, so a click never buries the rows that have a value under a block of blanks. Ties fall back to the name.
    /// </summary>
    internal IEnumerable<UninstallRowViewModel> Sort(IEnumerable<UninstallRowViewModel> rows)
    {
        var list = rows.ToList();
        var present = list.Where(row => HasValue(row, SortColumn)).ToList();
        var missing = list.Where(row => !HasValue(row, SortColumn)).OrderBy(row => row.SortName, StringComparer.CurrentCultureIgnoreCase);

        IOrderedEnumerable<UninstallRowViewModel> ordered = SortDescending
            ? present.OrderByDescending(row => Key(row, SortColumn), Comparer<IComparable>.Create(Compare))
            : present.OrderBy(row => Key(row, SortColumn), Comparer<IComparable>.Create(Compare));

        return ordered.ThenBy(row => row.SortName, StringComparer.CurrentCultureIgnoreCase).Concat(missing);
    }

    private static int Compare(IComparable left, IComparable right) =>
        left is string a && right is string b
            ? string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase)
            : left.CompareTo(right);

    private static bool HasValue(UninstallRowViewModel row, string column) => column switch
    {
        "publisher" => !string.IsNullOrWhiteSpace(row.Publisher),
        "version" => !string.IsNullOrWhiteSpace(row.Version),
        "size" => row.SizeBytes is > 0,
        "installed" => row.InstallDate is not null,
        "lastused" => row.LastUsedUtc is not null,
        _ => true,
    };

    private static IComparable Key(UninstallRowViewModel row, string column) => column switch
    {
        "publisher" => row.Publisher,
        "version" => VersionSortKey.For(row.Version),
        "size" => row.SizeBytes ?? 0L,
        "installed" => row.InstallDate ?? DateOnly.MinValue,
        "lastused" => row.LastUsedUtc ?? DateTime.MinValue,
        "risk" => (int)row.RiskLevel,
        _ => row.SortName,
    };

    /// <summary>Re-reads every text after a language change.</summary>
    public void RefreshText()
    {
        foreach (var row in _all)
            row.RefreshText();

        foreach (var section in Sections)
            section.RefreshText();

        RaiseTableState();
        OnPropertyChanged(nameof(PreviewNote));
        OnPropertyChanged(nameof(StatusText));
        UpdateSelectionState();
        RefreshSuggestionText();
        RefreshLeftoverText();
        Progress?.RefreshText();
    }

    /// <summary>Cancels a list read in flight and a run still going; the window closed for good.</summary>
    public void Discard()
    {
        _loadCts?.Cancel();
        _highlightCts?.Cancel();
        try
        {
            _runCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // the run ended in the same moment
        }
    }

    /// <summary>The app is closing: cancels the run and waits for it to wind down, but never longer than <paramref name="cap"/>.</summary>
    public async Task EndRunAsync(TimeSpan cap)
    {
        Discard();
        if (RunTask is { IsCompleted: false } run)
            await Task.WhenAny(run, Task.Delay(cap));
    }
}

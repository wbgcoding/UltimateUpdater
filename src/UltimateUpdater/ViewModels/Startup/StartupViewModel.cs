using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Scan;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.ViewModels.Startup;

/// <summary>
/// Backs the Startup window: one table per kind of entry (apps, services, scheduled tasks), a fuzzy search, a filter that
/// hides what Windows owns, and the actions of the row menus (<c>.Menu</c>, <c>.Actions</c>, <c>.Pins</c>) and the
/// startup impact (<c>.Impact</c>). It changes nothing by itself: every change goes through <see cref="StartupChanger"/>,
/// <see cref="StartupFolderEditor"/> and the elevated helper, which re-check what they are asked.
/// </summary>
public sealed partial class StartupViewModel : ObservableObject, IDisposable
{
    private readonly IStartupInventory _inventory;
    private readonly StartupChanger _changer;
    private readonly StartupFolderEditor _folders;
    private readonly SettingsService _settings;
    private readonly LoggingService _logging;
    private readonly StartupGuard _guard;
    private readonly StartupImpactLink? _impactLink;
    private readonly CancellationTokenSource _lifetime = new();

    internal StartupViewModel(
        IStartupInventory inventory, StartupChanger changer, StartupFolderEditor folders, SettingsService settings,
        LoggingService logging, StartupGuard guard, StartupImpactLink? impactLink = null)
    {
        _inventory = inventory;
        _changer = changer;
        _folders = folders;
        _settings = settings;
        _logging = logging;
        _guard = guard;
        _impactLink = impactLink;

        Sections =
        [
            new(StartupTab.Apps, "StartupTabApps", "apps"),
            new(StartupTab.Services, "StartupTabServices", "services"),
            new(StartupTab.Tasks, "StartupTabTasks", "tasks"),
        ];

        foreach (var section in Sections)
            section.Activated = picked => ActiveSection = picked;

        var last = Sections.FirstOrDefault(section =>
            string.Equals(section.SettingsName, settings.Current.StartupManager.LastTab, StringComparison.OrdinalIgnoreCase));
        activeSection = last ?? Sections[0];
        activeSection.IsActive = true;

        LocalizationService.Instance.PropertyChanged += OnLanguageChanged;
        if (impactLink is not null)
            impactLink.Coordinator.Changed += OnImpactChanged;
    }

    public LocalizationService Loc => LocalizationService.Instance;

    public ObservableCollection<StartupSectionViewModel> Sections { get; }

    /// <summary>The tab on show; the table lists its rows.</summary>
    [ObservableProperty]
    private StartupSectionViewModel activeSection;

    /// <summary>The read the last tab switch started; a test awaits it.</summary>
    internal Task PendingLoad { get; private set; } = Task.CompletedTask;

    partial void OnActiveSectionChanged(StartupSectionViewModel? oldValue, StartupSectionViewModel newValue)
    {
        foreach (var section in Sections)
            section.IsActive = ReferenceEquals(section, newValue);

        _settings.Current.StartupManager.LastTab = newValue.SettingsName;
        _settings.SaveDeferred();
        RaiseHidden();
        OnPropertyChanged(nameof(ShowsPinsLink));
        OnPropertyChanged(nameof(ShowsAddButton));
        OnPropertyChanged(nameof(ShowsAppColumns));
        OnPropertyChanged(nameof(ShowsServiceColumns));
        OnPropertyChanged(nameof(ShowsTaskColumns));
        OnPropertyChanged(nameof(NextRunColumnWidth));
        PendingLoad = LoadAsync(newValue, force: false);
    }

    /// <summary>The column header set of the tab on show (the rows carry the matching cells).</summary>
    public bool ShowsAppColumns => ActiveSection.Kind == StartupTab.Apps;

    public bool ShowsServiceColumns => ActiveSection.Kind == StartupTab.Services;

    public bool ShowsTaskColumns => ActiveSection.Kind == StartupTab.Tasks;

    /// <summary>The last table column (next run) takes room on the tasks tab only.</summary>
    public System.Windows.GridLength NextRunColumnWidth => new(ShowsTaskColumns ? 150 : 0);

    [ObservableProperty]
    private string searchText = string.Empty;

    partial void OnSearchTextChanged(string value) => ApplyFilterToAll();

    /// <summary>Hides the entries Windows owns (on by default, kept in the settings). Off: they show dimmed, the locked ones with a lock.</summary>
    public bool HideSystemEntries
    {
        get => _settings.Current.StartupManager.HideSystemEntries;
        set
        {
            if (HideSystemEntries == value)
                return;

            _settings.Current.StartupManager.HideSystemEntries = value;
            _settings.SaveDeferred();
            OnPropertyChanged();
            ApplyFilterToAll();
        }
    }

    /// <summary>System entries the filter keeps out of the tab on show.</summary>
    public int HiddenCount => ActiveSection.HiddenCount;

    public bool HasHidden => HiddenCount > 0;

    public string HiddenCountText => string.Format(
        System.Globalization.CultureInfo.CurrentCulture, Loc["StartupHiddenCount"], HiddenCount);

    private void RaiseHidden()
    {
        OnPropertyChanged(nameof(HiddenCount));
        OnPropertyChanged(nameof(HasHidden));
        OnPropertyChanged(nameof(HiddenCountText));
    }

    /// <summary>A change is running; the menus do nothing meanwhile.</summary>
    [ObservableProperty]
    private bool isBusy;

    /// <summary>The last result as a line under the header (a change that failed, a prompt that was turned down); empty when there is nothing to say.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string statusMessage = string.Empty;

    [ObservableProperty]
    private bool isStatusError;

    public bool HasStatus => StatusMessage.Length > 0;

    private void SetStatus(string text, bool error)
    {
        StatusMessage = text;
        IsStatusError = error;
    }

    private void ClearStatus() => SetStatus(string.Empty, false);

    /// <summary>The log the window writes its own faults to (a fault in a continuation it owns).</summary>
    internal LoggingService Logging => _logging;

    /// <summary>A row menu entry was clicked: its action runs, and a fault shows as the status line instead of ending the app.</summary>
    internal async Task InvokeMenuItemAsync(StartupMenuItem item)
    {
        try
        {
            await item.InvokeAsync();
        }
        catch (Exception ex)
        {
            _logging.Error("Startup window: a menu action faulted.", ex);
            SetStatus(LocalizationService.Instance["AutostartChangeFailed"], true);
        }
    }

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(ActiveSection, force: true);

    /// <summary>The window opened: the tab on show reads (the others wait until they are picked) and the startup figures follow.</summary>
    public async Task OpenAsync()
    {
        var load = LoadAsync(ActiveSection, force: false);
        PendingLoad = load;
        await Task.WhenAll(load, RefreshImpactOnOpenAsync());
    }

    internal async Task LoadAsync(StartupSectionViewModel section, bool force)
    {
        if (section.IsLoading || (section.HasLoaded && !force))
            return;

        section.IsLoading = true;
        section.LoadError = string.Empty;
        var token = _lifetime.Token;
        try
        {
            IReadOnlyList<StartupEntry> entries;
            switch (section.Kind)
            {
                case StartupTab.Apps:
                    entries = await _inventory.ReadAppsAsync(token);
                    break;
                case StartupTab.Services:
                    entries = await _inventory.ReadServicesAsync(token);
                    break;
                default:
                    var tasks = await _inventory.ReadTasksWithUnreadableAsync(token);
                    entries = tasks.Entries;
                    section.UnreadableCount = tasks.Unreadable;
                    break;
            }

            ApplyEntries(section, entries);
            section.HasLoaded = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // the window closed while the list was being read
        }
        catch (Exception ex)
        {
            _logging.Warn($"Startup window: could not read the {section.SettingsName} list: {ex.GetType().Name}.");
            section.LoadError = string.Format(
                System.Globalization.CultureInfo.CurrentCulture, Loc["StartupLoadFailed"], ex.Message);
        }
        finally
        {
            section.IsLoading = false;
        }
    }

    /// <summary>Merges a fresh read into the tab: a row that is still there keeps its object, so the table keeps its scroll position.</summary>
    private void ApplyEntries(StartupSectionViewModel section, IReadOnlyList<StartupEntry> entries)
    {
        var previous = new Dictionary<string, StartupRowViewModel>(StringComparer.Ordinal);
        foreach (var row in section.All)
            previous.TryAdd(row.Id, row);

        var next = new List<StartupRowViewModel>(entries.Count);
        foreach (var entry in entries)
        {
            if (previous.Remove(entry.Id, out var row))
            {
                row.Update(entry);
            }
            else
            {
                row = new StartupRowViewModel(entry) { MenuFactory = BuildMenu };
            }

            row.Impact = ImpactOf(entry);
            row.IsKeptOff = IsPinned(entry);
            next.Add(row);
        }

        section.All.Clear();
        section.All.AddRange(next);
        ApplyFilter(section);
    }

    private void ApplyFilterToAll()
    {
        foreach (var section in Sections)
            ApplyFilter(section);
    }

    private void ApplyFilter(StartupSectionViewModel section)
    {
        var query = SearchText.Trim();
        var hide = HideSystemEntries;
        var matching = section.All
            .Where(row => UpdateFilter.MatchesQuery(
                query, row.Name, row.Entry.ServiceName ?? row.Entry.TaskPath ?? row.Entry.Name, null, row.Publisher))
            .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var row in section.All)
            row.IsGreyed = !hide && row.IsSystem;

        section.Query = query;
        section.HiddenCount = hide ? matching.Count(row => row.IsSystem) : 0;
        section.Replace(hide ? matching.Where(row => !row.IsSystem).ToList() : matching);
        if (ReferenceEquals(section, ActiveSection))
            RaiseHidden();
    }

    /// <summary>Esc in the search box clears it first; true when there was something to clear.</summary>
    internal bool TryClearSearchOnEscape()
    {
        if (SearchText.Length == 0)
            return false;

        SearchText = string.Empty;
        return true;
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        foreach (var section in Sections)
            section.RefreshText();

        OnPropertyChanged(nameof(HiddenCountText));
        OnPropertyChanged(nameof(LastBootText));
    }

    public void Dispose()
    {
        LocalizationService.Instance.PropertyChanged -= OnLanguageChanged;
        if (_impactLink is not null)
            _impactLink.Coordinator.Changed -= OnImpactChanged;

        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}

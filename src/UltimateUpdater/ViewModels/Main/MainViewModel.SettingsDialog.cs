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
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Settings;

namespace UltimateUpdater.ViewModels.Main;

// The settings window and the ignore list: opening, wiring and closing them.
public partial class MainViewModel
{
    [RelayCommand]
    private void ShowSettings() => ShowSettingsAt(SettingsSection.Top);

    /// <summary>
    /// Opens the settings window scrolled to <paramref name="section"/>, or raises and scrolls the open one.
    /// The cleanup window's automation button calls <c>ShowSettingsAt(SettingsSection.AutoCleanup)</c>; the startup
    /// guard link uses <c>SettingsSection.StartupGuard</c>.
    /// </summary>
    internal void ShowSettingsAt(SettingsSection section)
    {
        // An open settings window is only raised (and scrolled when a place was asked for): a second view model would subscribe to the main window for nothing and its window would be thrown away by ShowOwned.
        var existing = Application.Current?.Windows.OfType<SettingsWindow>().FirstOrDefault(open => open.IsLoaded);
        if (existing is not null)
        {
            existing.Activate();
            if (section != SettingsSection.Top)
                existing.ScrollToSection(section);
            return;
        }

        // Non-modal, so the follow-up work belongs in the Closed callback: the line after ShowOwned does not mean the window is gone.
        var openStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var window = new SettingsWindow(CreateSettingsViewModel());
        if (section != SettingsSection.Top)
        {
            // The page has no size before it is rendered, so the scroll waits for the first frame.
            void OnRendered(object? sender, EventArgs e)
            {
                window.ContentRendered -= OnRendered;
                window.ScrollToSection(section);
            }

            window.ContentRendered += OnRendered;
        }

        ShowOwned(window, onClosed: OnSettingsClosed, openStarted);
    }

    internal SettingsViewModel CreateSettingsViewModel()
    {
        var settingsViewModel = new SettingsViewModel(
            _settings, _logging, _themeService, _autostart, _scanOrchestrator.SourceIds,
            CheckForUpdatesInteractiveAsync, IgnoredPackageNames(), _scanOrchestrator.IsKnownNotInstalled);

        // The language is switched in that window, and the main window's computed text, rows and other dialogs have no binding to it, so they are re-raised as soon as it changes, not when the window closes.
        settingsViewModel.LanguageChanged += RefreshLocalizedText;

        // Removing an entry in the ignore list dialog takes effect in the table at once.
        settingsViewModel.IgnoreListChanged += ResyncIgnoreState;
        settingsViewModel.DataReset += OnDataReset;
        settingsViewModel.CleanupHintChanged += RefreshCleanupHint;

        // The automation page reads the task sync, the service and the stored last runs of the running app.
        settingsViewModel.AttachAutomation(AutomationLinks ?? new SettingsAutomationLinks());
        settingsViewModel.OpenCleanupProfile = _ => ShowCleanup();
        _openSettingsViewModel = settingsViewModel;

        // An ignore made in the table while the ignore list dialog is open shows up there at once. The forwarder is removed when the settings window closes, so this view model never keeps a dead settings view model alive.
        if (_forwardIgnoreMarks is not null)
            IgnoreMarksChanged -= _forwardIgnoreMarks;
        _forwardIgnoreMarks = settingsViewModel.RefreshOpenIgnoreList;
        IgnoreMarksChanged += _forwardIgnoreMarks;
        return settingsViewModel;
    }

    /// <summary>A factory reset deletes the files and resets settings.json, but this view model still holds the old state in memory: the enrichment cache would write itself back, rollbacks would stay offered for deleted history, and the view state and column layout written on exit would undo the reset.</summary>
    private void OnDataReset()
    {
        _enrichmentCache.Clear();
        _history.InvalidateRollbackIndex();
        ShowIgnored = _settings.Current.Ui.ShowIgnored;
        HideManual = _settings.Current.Ui.HideManual;
        GroupBy = NormalizeGroupBy(_settings.Current.Ui.GroupBy);
        ResetMainTableLayout();
        RefreshCleanupHint();
    }

    /// <summary>Package key to display name for every row and child row, so the ignore list can show names instead of raw settings keys.</summary>
    internal IReadOnlyDictionary<string, string> IgnoredPackageNames()
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in Updates)
        {
            names[PackageKey(row.Item)] = row.Name;
            foreach (var child in row.Children)
                names[PackageKey(child.Item)] = child.Name;
        }

        return names;
    }

    private Action? _forwardIgnoreMarks;

    /// <summary>
    /// Opens the ignore list from the main window (the "Ignored" filter chip and the row menu), the same single
    /// window the settings open. An entry removed there takes effect in the table at once, and an ignore made in
    /// the table while it is open shows up there.
    /// </summary>
    [RelayCommand]
    private void ShowIgnoreList() =>
        IgnoreListWindow.ShowSingle(CreateMainIgnoreList, Application.Current?.MainWindow, closed => ReleaseMainIgnoreList(closed));

    void IRowActions.ShowIgnoreList() => ShowIgnoreList();

    internal IgnoreListViewModel CreateMainIgnoreList()
    {
        var viewModel = new IgnoreListViewModel(_settings, IgnoredPackageNames());
        viewModel.Changed += ResyncIgnoreState;
        IgnoreMarksChanged += viewModel.Refresh;
        return viewModel;
    }

    internal void ReleaseMainIgnoreList(IgnoreListViewModel viewModel)
    {
        viewModel.Changed -= ResyncIgnoreState;
        IgnoreMarksChanged -= viewModel.Refresh;
    }

    /// <summary>What the automation page needs of the running app. Set by the app once the background task sync exists; null in a view model built without it.</summary>
    internal SettingsAutomationLinks? AutomationLinks { get; set; }

    private SettingsViewModel? _openSettingsViewModel;

    private void OnSettingsClosed()
    {
        _openSettingsViewModel?.DetachAutomation();
        _openSettingsViewModel = null;

        if (_forwardIgnoreMarks is not null)
        {
            IgnoreMarksChanged -= _forwardIgnoreMarks;
            _forwardIgnoreMarks = null;
        }

        // The settings window can change theme and language, so mirror them into the main window's own pickers.
        SelectedTheme = _settings.Current.Ui.Theme;
        SelectedLanguage = _settings.Current.Ui.Language;

        // Sources are switched from the settings window too, and the pills read their state only at creation.
        var switchedOff = new List<string>();
        foreach (var (sourceId, pill) in _providerStatusById)
        {
            var enabled = IsSourceEnabled(sourceId);
            if (pill.IsEnabled && !enabled)
                switchedOff.Add(sourceId);
            pill.IsEnabled = enabled;
        }

        if (switchedOff.Count > 0)
        {
            // Same as the pill menu's switch: a source that is off shows no rows, so a filter on it would only show an empty table, and a hidden row must not stay ticked and be installed anyway.
            if (SourceFilter is { } active && switchedOff.Contains(active, StringComparer.OrdinalIgnoreCase))
                SourceFilter = null;

            SetSelected(Updates.Where(r => switchedOff.Contains(r.Item.SourceId, StringComparer.OrdinalIgnoreCase)).ToList(), selected: false);
            ApplyFilter();
            RefreshHeader();
            RefreshSelectionState();
        }

        ResyncIgnoreState();

        // Scheduled runs may have changed: the protected service config follows now, not on every click.
        _settings.NotifyEditingFinished();
    }

    /// <summary>Re-syncs the rows' ignore and snooze marks to the possibly changed settings lists.</summary>
    private void ResyncIgnoreState()
    {
        foreach (var row in Updates)
        {
            row.IsIgnored = IsIgnored(row.Item);
            row.IsIgnoredAllVersions = _settings.Current.Excludes.Contains(PackageKey(row.Item));
            row.IsAlwaysSelected = IsAlwaysSelected(row.Item);
            ApplySnoozeState(row);
            row.RefreshAutoUpdateState();
        }

        ApplyFilter();

        // It also changes what the headline counts.
        RefreshHeader();
    }
}

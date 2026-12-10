using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Startup;
using UltimateUpdater.ViewModels.Startup;
using UltimateUpdater.Views.Startup;

namespace UltimateUpdater.ViewModels.Main;

// The Startup window: opened from the toolbar and Ctrl+T.
public partial class MainViewModel
{
    /// <summary>Test seam: the view model the window opens on; null builds the real one.</summary>
    internal Func<StartupViewModel>? StartupViewModelOverride { get; set; }

    /// <summary>
    /// The Startup window. Unowned and independent like the cleanup and uninstaller windows, so the main window stays
    /// usable beside it. One at a time: a second click raises the open one. The view model belongs to its window (it is
    /// disposed with it), so a reopened window always lists the current state.
    /// </summary>
    [RelayCommand]
    private void ShowStartupManager()
    {
        var openStarted = System.Diagnostics.Stopwatch.GetTimestamp();

        // Asked before the view model is built: ShowOwned would raise the open one and drop the new window unshown, leaving the new view model subscribed to the language service.
        if (IsOpen<StartupWindow>())
            return;

        ShowOwned(new StartupWindow(EnsureStartupViewModel()), openStarted: openStarted, independent: true);
    }

    /// <summary>
    /// Opens the Startup window (or raises the open one) on the tab of <paramref name="kind"/> with <paramref name="name"/>
    /// in its search box: the uninstaller's "Still registered" lines lead here. It only shows; nothing is changed.
    /// </summary>
    internal void ShowStartupManagerAt(StartupKind kind, string name)
    {
        var tab = kind switch
        {
            StartupKind.Service => StartupTab.Services,
            StartupKind.Task => StartupTab.Tasks,
            _ => StartupTab.Apps,
        };

        var open = Application.Current?.Windows.OfType<StartupWindow>().FirstOrDefault(window => window.IsLoaded);
        if (open?.DataContext is StartupViewModel shown)
        {
            open.Activate();
            ShowEntry(shown, tab, name);
            return;
        }

        var openStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var model = EnsureStartupViewModel();
        ShowEntry(model, tab, name);
        ShowOwned(new StartupWindow(model), openStarted: openStarted, independent: true);
    }

    private static void ShowEntry(StartupViewModel model, StartupTab tab, string name)
    {
        model.ActiveSection = model.Sections.First(section => section.Kind == tab);
        model.SearchText = name;
    }

    /// <summary>A fresh view model with the main window's wiring: "Uninstall" opens the uninstaller on the program, the pins link opens its Settings card.</summary>
    internal StartupViewModel EnsureStartupViewModel()
    {
        var model = StartupViewModelOverride?.Invoke() ?? CreateStartupViewModel();
        model.UninstallRequested = OpenUninstallerFor;
        model.OpenSettingsRequested = () => ShowSettingsAt(SettingsSection.StartupGuard);
        return model;
    }

    private StartupViewModel CreateStartupViewModel()
    {
        var registryBackup = _settings.Current.RegistryCleanup;
        var changer = new StartupChanger(_logging, registryBackup, _elevated);
        var folders = new StartupFolderEditor(_logging, registryBackup, _elevated);
        var guard = new StartupGuard(_logging, new AutomationStateStore(_logging), new StartupAppReader(_logging), changer);
        return new StartupViewModel(new StartupInventory(_logging), changer, folders, _settings, _logging, guard, CreateImpactLink());
    }

    /// <summary>The measuring of the startup impact; none in a mock session or without the elevated helper, which hides the column's button.</summary>
    private StartupImpactLink? CreateImpactLink()
    {
        if (_elevated is null || _installQueue.IsMockSession || Application.Current is not App { StartupImpact: { } coordinator })
            return null;

        return new StartupImpactLink(
            coordinator,
            new ElevatedStartupImpactHost(_elevated),
            () => ServiceAvailability.Current(_settings.Current.Automation).Route == BackgroundRoute.Service,
            cancellation => ServiceControlClient.Default(_logging).StartupImpactAsync(cancellation));
    }

    /// <summary>"Uninstall" in a startup row: the uninstaller opens with the program's name in its search box. A running removal keeps its own progress window.</summary>
    private void OpenUninstallerFor(StartupEntry entry)
    {
        ShowUninstaller();
        if (_uninstallerViewModel is { IsBusy: false } uninstaller)
            uninstaller.SearchText = string.IsNullOrWhiteSpace(entry.DisplayName) ? entry.Name : entry.DisplayName;
    }
}

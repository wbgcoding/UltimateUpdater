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

// The uninstaller window: its view model, run progress and the listing prefetch.
public partial class MainViewModel
{
    /// <summary>The view model the window opens on: the running one while it is busy, else a fresh one so the list never opens stale.</summary>
    internal UninstallerViewModel EnsureUninstallerViewModel()
    {
        if (_uninstallerViewModel is null || !_uninstallerViewModel.IsBusy)
        {
            if (_uninstallerViewModel is not null)
            {
                _uninstallerViewModel.PropertyChanged -= OnUninstallerPropertyChanged;
                _uninstallerViewModel.Discard();
            }

            _uninstallerViewModel = new UninstallerViewModel(
                UninstallerBackendOverride?.Invoke() ?? new UninstallerBackend(_logging, _elevated, _settings, _history, UninstallPrefetch, _iconCache),
                _logging, _settings)
            {
                UsageReader = UninstallerBackendOverride is null ? ProgramUsageReader.Read : null,
            };
            _uninstallerViewModel.PropertyChanged += OnUninstallerPropertyChanged;
            _uninstallerViewModel.ProgressRequested = ShowUninstallProgress;
            _uninstallerViewModel.SelfUninstallBlocker = SelfUninstallBlockText;
            _uninstallerViewModel.RestartRequest = RequestUninstallRestartAsync;
            _uninstallerViewModel.StartupRequested = ShowStartupManagerAt;
            WatchUninstallProgress();
            SyncUninstallRun();
        }

        return _uninstallerViewModel;
    }

    /// <summary>"Restart now" in the uninstall result: the same countdown window as every other restart, owned by the progress window when it is open. A cancel changes nothing.</summary>
    private static Task RequestUninstallRestartAsync(string reason)
    {
        var owner = Application.Current?.Windows.OfType<UninstallProgressWindow>().FirstOrDefault(open => open.IsLoaded);
        return PowerActionPrompt.RunAsync(PowerAction.Restart, reason, owner);
    }

    /// <summary>The progress window of an uninstall run: opened when a run starts and by "Show progress", raised when it is already up. A window left over from another uninstaller object is replaced.</summary>
    private void ShowUninstallProgress(UninstallProgressViewModel progress)
    {
        var existing = Application.Current?.Windows.OfType<UninstallProgressWindow>().FirstOrDefault(open => open.IsLoaded);
        if (existing is not null && ReferenceEquals(existing.Source, progress.Owner))
        {
            // Raised, not rebuilt: a second window object that never shows would keep its clock and subscriptions.
            existing.DataContext = progress;
            if (existing.WindowState == WindowState.Minimized)
                existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        existing?.Close();

        // The window starts hidden and shows with its first frame, not with a flash of an empty one.
        ShowOwned(new UninstallProgressWindow(progress), independent: true);
    }

    private UninstallerViewModel? _uninstallerViewModel;

    /// <summary>What still works besides the uninstaller's own run, said for the person; null when the app may remove itself.</summary>
    private string? SelfUninstallBlockText()
    {
        if (IsCleanupRunning)
            return Loc["UninstallSelfBusyCleanup"];

        if (Services.Cleanup.DefragRunState.IsRunning)
            return Loc["UninstallSelfBusyOptimize"];

        return IsInstalling || SelfUpdateInProgress || _installActivityRunning || _installPending.Count > 0 || _installPreflightsOpen > 0 || _mappedUninstalls.Count > 0
            ? Loc["UninstallSelfBusyWork"]
            : null;
    }

    /// <summary>True while an uninstall run, its wrap-up or its leftover work is going on, whether or not the window is open.</summary>
    internal bool UninstallIsBusy => _uninstallerViewModel?.IsBusy == true;

    /// <summary>A waiting self-update re-checks once the uninstaller's work has ended; the toolbar follows the run.</summary>
    private void OnUninstallerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UninstallerViewModel.IsBusy))
            ApplyWaitingSelfUpdateWhenIdle();

        if (e.PropertyName is nameof(UninstallerViewModel.Progress))
            WatchUninstallProgress();

        if (e.PropertyName is nameof(UninstallerViewModel.IsRunning) or nameof(UninstallerViewModel.IsFinishing)
            or nameof(UninstallerViewModel.Progress) or nameof(UninstallerViewModel.IsBusy))
        {
            SyncUninstallRun();
        }
    }

    private UninstallProgressViewModel? _watchedUninstallProgress;

    /// <summary>The toolbar's percent comes from the run's progress object, which a new run replaces.</summary>
    private void WatchUninstallProgress()
    {
        if (_watchedUninstallProgress is not null)
            _watchedUninstallProgress.PropertyChanged -= OnUninstallProgressChanged;

        _watchedUninstallProgress = _uninstallerViewModel?.Progress;
        if (_watchedUninstallProgress is not null)
            _watchedUninstallProgress.PropertyChanged += OnUninstallProgressChanged;
    }

    private void OnUninstallProgressChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UninstallProgressViewModel.Percent))
            SyncUninstallRun();
    }

    private void SyncUninstallRun()
    {
        var running = _uninstallerViewModel is { IsRunning: true } or { IsFinishing: true };
        UninstallRunPercent = running ? _uninstallerViewModel?.Progress?.Percent ?? 0 : 0;
        IsUninstallRunning = running;
    }

    /// <summary>True while an uninstall run (or its wrap-up) goes on, whether or not a window is open.</summary>
    [ObservableProperty]
    private bool isUninstallRunning;

    partial void OnIsUninstallRunningChanged(bool value)
    {
        InstallSelfUpdateCommand.NotifyCanExecuteChanged();
        ApplyWaitingSelfUpdateWhenIdle();
        NotifyToolbarUninstaller();
    }

    private int _uninstallRunPercent;

    /// <summary>The uninstall run's progress in whole percent, the figure of the progress window's bar.</summary>
    internal int UninstallRunPercent
    {
        get => _uninstallRunPercent;
        set
        {
            if (!SetProperty(ref _uninstallRunPercent, value))
                return;

            if (IsUninstallRunning)
                NotifyToolbarUninstaller();
        }
    }

    /// <summary>The toolbar button's word: "Deinstallieren" at rest, "Deinstallation 47 %" while a run goes, also with every window closed.</summary>
    public string ToolbarUninstallerText => IsUninstallRunning
        ? string.Format(Loc["ToolbarUninstallRunning"], UninstallRunPercent)
        : Loc["ToolbarUninstallerLabel"];

    /// <summary>The extra tooltip line of the toolbar button: the run's progress while an uninstall goes, so the icon-only button of a narrow window still tells it. Empty at rest.</summary>
    public string ToolbarUninstallerHintText => IsUninstallRunning ? ToolbarUninstallerText : string.Empty;

    /// <summary>The toolbar button's accessible name: the run's progress while an uninstall goes (the label is hidden in a narrow window), else the window's title.</summary>
    public string ToolbarUninstallerAutomationName => IsUninstallRunning ? ToolbarUninstallerText : Loc["UninstallerTitle"];

    private void NotifyToolbarUninstaller()
    {
        OnPropertyChanged(nameof(ToolbarUninstallerText));
        OnPropertyChanged(nameof(ToolbarUninstallerHintText));
        OnPropertyChanged(nameof(ToolbarUninstallerAutomationName));
    }

    /// <summary>The app is quitting: cancels a running uninstall and waits up to <paramref name="cap"/> for it to wind down.</summary>
    internal Task EndUninstallRunAsync(TimeSpan cap) => _uninstallerViewModel?.EndRunAsync(cap) ?? Task.CompletedTask;

    /// <summary>Lets a test open the window on a fake machine.</summary>
    internal Func<IUninstallerBackend>? UninstallerBackendOverride { get; set; }

    /// <summary>Set by the app once the session is a real, attended one. Off by default so a view model built in a test never reads the machine it runs on.</summary>
    internal bool UninstallPrefetchAllowed { get; set; }

    /// <summary>The once-per-session background read of the uninstaller listing, or null before it was started.</summary>
    internal UninstallListingPrefetch? UninstallPrefetch { get; private set; }

    private bool _uninstallPrefetchStarted;

    /// <summary>
    /// After the first finished update scan, while nothing is being installed, reads the uninstaller listing in the
    /// background (unelevated, low priority) and saves it, so the window opens on fresh rows. Once per session: a scan
    /// that ends while work is running leaves the chance for the next one.
    /// </summary>
    internal void StartUninstallPrefetchIfWanted()
    {
        if (_uninstallPrefetchStarted)
            return;

        if (!UninstallPrefetchAllowed || _installQueue.IsMockSession)
        {
            _uninstallPrefetchStarted = true;
            return;
        }

        if (WorkIsRunning)
            return;

        _uninstallPrefetchStarted = true;
        var reader = UninstallerBackendOverride?.Invoke() ?? new UninstallerBackend(_logging, elevated: null, _settings, _history);
        UninstallPrefetch = new UninstallListingPrefetch(reader, _logging);
        UninstallPrefetch.Start();
    }

    /// <summary>The app is exiting: a read still going is cancelled.</summary>
    internal void CancelUninstallPrefetch() => UninstallPrefetch?.Cancel();
}

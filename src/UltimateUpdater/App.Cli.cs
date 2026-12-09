using System.IO;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.Services.Cli;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater;

// The command line run (--list, --install, --cleanup, --help): no window, no tray icon, one command, then out.
public partial class App : Application
{
    /// <summary>
    /// Runs the command line when the arguments name one, and says so. False means this is a normal start and nothing
    /// was touched. Called right after the elevated-worker branch and before the single-instance lock, so a usage
    /// error or <c>--help</c> never needs the lock, while a command that reads or changes anything refuses with exit
    /// code 3 when a window or tray copy (or another command line run) holds it. The lock is the same atomic one the
    /// window takes, so no second installer can start beside a running copy.
    /// </summary>
    private async Task<bool> TryRunCommandLineAsync(string[] args, LoggingService logging)
    {
        var parsed = CliArguments.Parse(args);
        if (!parsed.IsCli)
            return false;

        // Nothing may ask a question: a dialog nobody can see would hold the run for ever.
        Dialogs.SuppressInteractiveDialogs = true;

        // Before any service exists: child tools must not read code or config from the caller's folder.
        CliStartup.EnterSafeWorkingDirectory();

        using var console = CliConsole.Open();
        var exitCode = CliRunner.ExitUsage;
        try
        {
            if (parsed.Command is not { } command)
            {
                var message = parsed.Error ?? "wrong arguments";
                exitCode = new CliRunner(console, logging).Usage(message);
                logging.Info($"cli: usage error exit {exitCode}");
            }
            else if (command.Kind == CliCommandKind.Help)
            {
                exitCode = await new CliRunner(console, logging).RunAsync(command, CancellationToken.None);
            }
            else if (SingleInstanceService.TryAcquireStrict(logging) is var lockResult
                && lockResult != SingleInstanceService.LockResult.Acquired)
            {
                var language = CliStartup.ReadSavedLanguage(Path.Combine(AppPaths.DataDirectory, "settings.json"));
                console.WriteErrorLine(lockResult == SingleInstanceService.LockResult.AlreadyRunning
                    ? CliStartup.AlreadyRunningText(language)
                    : CliStartup.LockUnavailableText(language));
                exitCode = CliRunner.ExitAlreadyRunning;
                logging.Info($"cli: refused, the single-instance lock is {lockResult}, exit {exitCode}");
            }
            else
            {
                // Ctrl+C and a closing console cancel the run through its token, so it stops cleanly.
                using var interrupt = new CliInterrupt();
                try
                {
                    CliRunMarker.Hold();
                    exitCode = await new CliRunner(console, logging, BuildCliServices(command, logging)).RunAsync(command, interrupt.Token);
                }
                finally
                {
                    // The elevated helper goes first: the lock must outlive everything this run started, or a second run
                    // could begin beside a helper that is still winding down.
                    await ReleaseElevatedAsync();
                    CliRunMarker.Release();
                    SingleInstanceService.Release();
                }
            }
        }
        catch (Exception ex)
        {
            logging.Error("cli: the run failed", ex);
            exitCode = CliRunner.ExitFailed;
        }

        Environment.ExitCode = exitCode;
        Shutdown(exitCode);
        return true;
    }

    /// <summary>Closes the run's elevated helper (it never throws) and waits a bounded time for it, so the lock is released last.</summary>
    private async Task ReleaseElevatedAsync()
    {
        if (_elevated is null)
            return;

        try
        {
            await _elevated.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException)
        {
            // The exit path waits for it once more; the process ends right after either way.
        }
    }

    /// <summary>
    /// The same parts the window uses, built only for what the command needs. Output is English whatever language the
    /// window is set to, so a script can parse it. <c>--mock-sources</c> swaps in the fake sources (and tells the install
    /// queue not to elevate for them), exactly as the window does.
    /// </summary>
    private CliServices BuildCliServices(CliCommand command, LoggingService logging)
    {
        LocalizationService.Instance.Apply("en");
        var settings = new SettingsService(logging);

        var needsScan = command.Kind == CliCommandKind.Install
            || (command.Kind == CliCommandKind.List && command.ListTarget == CliListTarget.Updates);
        var needsPrograms = command.Kind == CliCommandKind.List && command.ListTarget == CliListTarget.Programs;
        var needsProfiles = command.Kind == CliCommandKind.Cleanup
            || (command.Kind == CliCommandKind.List && command.ListTarget == CliListTarget.Profiles);

        ScanOrchestrator? scan = null;
        InstallQueue? queue = null;
        Services.Install.InstallBlockers? blockers = null;
        HistoryService? history = null;
        IHeadlessCleanupRunner? cleanup = null;
        if (needsScan)
        {
            Services.Security.MalwareScanner.ScanDownloads = settings.Current.Security.ScanDownloads;
            var sources = command.MockSources
                ? MockUpdateSource.CreateAll(showcase: false)
                : SourceRegistry.CreateAll(logging);
            scan = new ScanOrchestrator(
                sources, logging, id => settings.Current.Sources.GetValueOrDefault(id, true),
                maxParallelSources: () => settings.Current.Scan.MaxParallelSources);

            if (command.Kind == CliCommandKind.Install)
            {
                // As early as the window does it: before anything can start an elevated job.
                ElevationService.LockSelfImage(logging);
                history = new HistoryService(logging);

                // The one administrator prompt for the run, shared by every admin item, disposed with the app.
                _elevated = new ElevatedHost(logging);
                queue = new InstallQueue(sources, settings, history, logging, _elevated, isMockSession: command.MockSources);
                blockers = new Services.Install.InstallBlockers(
                    new Services.Sources.Shared.InstallLocationResolver(WindowsRegistryView.Instance),
                    packagedApps: new Services.Platform.PackagedApps(WindowsRegistryView.Instance));
            }
        }

        var profiles = needsProfiles ? new CleanupProfileStore(settings, logging) : null;
        if (command.Kind == CliCommandKind.Cleanup && profiles is not null)
        {
            // The same runner the scheduled cleanups use. It builds its view model here, on the UI thread, and shares
            // the one elevated helper (one Windows prompt) that the app disposes on exit.
            ElevationService.LockSelfImage(logging);
            _elevated = new ElevatedHost(logging);
            var host = _elevated;
            cleanup = new CleanupHeadlessRunner(
                () => new CleanupViewModel(new CleanupService(logging), logging, settings, host),
                profiles, logging, new CustomCleanupTaskStore(settings, logging), new CustomCleanupExecutor(logging), elevated: host);
        }

        return new CliServices
        {
            Settings = settings,
            Scan = scan,
            Queue = queue,
            Blockers = blockers,
            History = history,
            Profiles = profiles,
            Cleanup = cleanup,
            ReadPrograms = needsPrograms
                ? token => new InstalledProgramInventory(
                    WindowsRegistryView.Instance, new AppxPackageReader(), new WingetListReader()).ReadAsync(token)
                : null,
        };
    }
}

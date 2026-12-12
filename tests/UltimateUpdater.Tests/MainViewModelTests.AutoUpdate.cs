using System.Net.Http;
using UltimateUpdater.Models;
using UltimateUpdater.Models.Settings;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.BackgroundService;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.SelfUpdate;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.ViewModels.Automation;

namespace UltimateUpdater.Tests;

/// <summary>The automatic update run: what it installs, what it skips, what it asks and how it tells the user.</summary>
public partial class MainViewModelTests
{
    /// <summary>A package id the install blocker table knows: it counts as running while the fake process list holds "devenv".</summary>
    private const string RunningProgramId = "Microsoft.VisualStudio.Product.Community";

    private sealed record AutoRig(
        MainViewModel ViewModel,
        ElevatedHost Host,
        SettingsService Settings,
        List<string> Messages,
        List<string> AdminSkipped,
        List<AutomationPromptViewModel> Prompts);

    private static AutoRig CreateAutoRig(
        AutomationMode mode,
        BackgroundRoute route,
        params IUpdateSource[] sources)
    {
        var logging = new LoggingService();
        var settings = new SettingsService(logging, Path.Combine(TestTempRun.Create("wu-vm-auto-"), "settings.json"));
        settings.Current.Ui.Language = "en";
        settings.Current.SelfUpdate.Enabled = false;
        settings.Current.Automation.Update.Enabled = true;
        settings.Current.Automation.Update.Mode = mode;

        var history = new HistoryService(logging);
        var notifications = new NotificationService(settings, logging) { RaiseWithoutApplicationForTest = true };
        var host = new ElevatedHost(logging);
        IReadOnlyList<IUpdateSource> all = sources;
        var viewModel = new MainViewModel(
            settings, logging, new ThemeService(), new ScanOrchestrator(all, logging),
            new IconCacheService(logging), new InstallQueue(all, settings, history, logging, elevated: host), history,
            new AutostartService(logging), notifications,
            new SelfUpdateService(new HttpClient(), logging, new PublicUpdateChannel(logging)), all,
            elevated: host,
            installBlockers: new Services.Install.InstallBlockers(runningProcessNames: () => ["devenv"]))
        {
            AutoUpdatePollInterval = TimeSpan.FromMilliseconds(10),
            AutomaticRouteOverride = () => route,
        };

        var messages = new List<string>();
        notifications.NotificationRequested += (_, message) => messages.Add(message);

        var adminSkipped = new List<string>();
        viewModel.AdminSkippedHandler = rows =>
        {
            adminSkipped.AddRange(rows.Select(row => row.Item.Id));
            return Task.CompletedTask;
        };

        var prompts = new List<AutomationPromptViewModel>();
        viewModel.AutomationPrompts = new AutomationPromptService(isUserBusy: () => false);
        return new AutoRig(viewModel, host, settings, messages, adminSkipped, prompts);
    }

    private static void RunAutoUpdate(AutoRig rig)
    {
        QuietMode.OverrideForTest = () => false;
        try
        {
            Assert.True(Pump(rig.ViewModel.RunAutoUpdateAsync(CancellationToken.None)));
        }
        finally
        {
            QuietMode.OverrideForTest = null;
        }
    }

    private static UpdateRowViewModel AutoRow(AutoRig rig, string id) => rig.ViewModel.Updates.Single(row => row.Item.Id == id);

    /// <summary>Automatic mode installs what it may, never closes a running program (that row is skipped and counted), leaves admin rows to the service and says it all in one balloon.</summary>
    [Fact]
    public void Automatic_mode_installs_the_rest_skips_the_running_program_and_hands_admin_rows_over()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(
                AutomationMode.Automatic, BackgroundRoute.InProcess,
                new OneShotSource("pip", Item("requests", "requests", "pip"), Item(RunningProgramId, "Visual Studio", "pip")),
                new OneShotSource("winget", Item("Vendor.Admin", "Admin tool", "winget")));

            RunAutoUpdate(rig);

            Assert.Equal(RowInstallState.Succeeded, AutoRow(rig, "requests").InstallState);
            Assert.Equal(RowInstallState.Idle, AutoRow(rig, RunningProgramId).InstallState);
            Assert.Equal(RowInstallState.Idle, AutoRow(rig, "Vendor.Admin").InstallState);
            Assert.Equal(["Vendor.Admin"], rig.AdminSkipped);

            var message = Assert.Single(rig.Messages);
            Assert.Contains("requests was updated automatically.", message);
            Assert.Contains("1 skipped because they are running", message);

            // A click on that balloon shows exactly the skipped row.
            rig.ViewModel.SelectRowsOfLastBalloon();
            Assert.Equal([RunningProgramId], rig.ViewModel.Updates.Where(row => row.IsSelected).Select(row => row.Item.Id).ToList());
        });
    }

    /// <summary>Another balloon after the run's own forgets the selection: a click on it must not select rows it never spoke about.</summary>
    [Fact]
    public void A_later_balloon_ends_the_selection_of_the_runs_balloon()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(
                AutomationMode.Automatic, BackgroundRoute.InProcess,
                new OneShotSource("pip", Item(RunningProgramId, "Visual Studio", "pip")));

            RunAutoUpdate(rig);
            Assert.Single(rig.Messages);

            // The reboot notice is a different message on the same service.
            var notificationField = typeof(MainViewModel).GetField("_notifications", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            QuietMode.OverrideForTest = () => false;
            try
            {
                ((NotificationService)notificationField.GetValue(rig.ViewModel)!).NotifyRebootNeeded(1);
            }
            finally
            {
                QuietMode.OverrideForTest = null;
            }

            rig.ViewModel.SelectRowsOfLastBalloon();
            Assert.DoesNotContain(rig.ViewModel.Updates, row => row.IsSelected);
        });
    }

    /// <summary>With the service route the admin rows run through the worker the service starts, and the route the run borrowed is given back afterwards.</summary>
    [Fact]
    public void Automatic_mode_asks_the_service_for_the_worker_and_gives_the_route_back()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(
                AutomationMode.Automatic, BackgroundRoute.Service,
                new OneShotSource("winget", Item("Vendor.Admin", "Admin tool", "winget")));
            var starts = 0;
            var routeSetOnEveryStart = true;
            rig.Host.EnsureStartedOverrideForTest = _ =>
            {
                starts++;
                routeSetOnEveryStart &= rig.Host.ServiceRoute is not null;
                return Task.FromResult(true);
            };

            RunAutoUpdate(rig);

            Assert.True(starts >= 1, "The run never asked for the worker.");
            Assert.True(routeSetOnEveryStart, "The worker must only be started through the service route.");
            Assert.Null(rig.Host.ServiceRoute);
            Assert.Empty(rig.AdminSkipped);
            Assert.NotEqual(RowInstallState.Idle, AutoRow(rig, "Vendor.Admin").InstallState);
        });
    }

    /// <summary>A service that cannot start the worker (a standard account, no admin scope) leaves the admin row for the "admin parts skipped" window and never falls back to a consent prompt.</summary>
    [Fact]
    public void A_failed_worker_start_hands_the_admin_rows_over_and_installs_nothing_of_them()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(
                AutomationMode.Automatic, BackgroundRoute.Service,
                new OneShotSource("winget", Item("Vendor.Admin", "Admin tool", "winget")));
            rig.Host.EnsureStartedOverrideForTest = _ => Task.FromResult(false);

            RunAutoUpdate(rig);

            Assert.Equal(["Vendor.Admin"], rig.AdminSkipped);
            Assert.Equal(RowInstallState.Idle, AutoRow(rig, "Vendor.Admin").InstallState);
            Assert.Null(rig.Host.ServiceRoute);
        });
    }

    /// <summary>A service worker that outlived an earlier run is no worker for a run without the service route: the admin row is handed over, nothing is queued to it and no prompt can follow.</summary>
    [Fact]
    public void A_lingering_service_worker_is_not_used_by_a_run_without_the_service_route()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(
                AutomationMode.Automatic, BackgroundRoute.InProcess,
                new OneShotSource("winget", Item("Vendor.Admin", "Admin tool", "winget")));
            using var workerToApp = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In);
            using var appToWorker = new MemoryStream();
            using var workerEnd = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.Out, workerToApp.ClientSafePipeHandle);
            rig.Host.AttachSessionForTest(
                new StreamReader(workerToApp, System.Text.Encoding.UTF8),
                new StreamWriter(appToWorker, new System.Text.UTF8Encoding(false)) { AutoFlush = true },
                viaService: true);

            RunAutoUpdate(rig);

            Assert.Equal(["Vendor.Admin"], rig.AdminSkipped);
            Assert.Equal(RowInstallState.Idle, AutoRow(rig, "Vendor.Admin").InstallState);
            Assert.Equal(0, appToWorker.Length);

            // The worker goes away first so the pump reads end-of-stream; the dispose is pumped, never
            // blocked on, because its cleanup may hop back to this dispatcher.
            workerEnd.Dispose();
            Pump(rig.Host.DisposeAsync().AsTask());
        });
    }

    /// <summary>Ask mode shows one window; "Not now" changes nothing.</summary>
    [Fact]
    public void Ask_mode_not_now_installs_nothing()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(AutomationMode.Ask, BackgroundRoute.InProcess, new OneShotSource("pip", Item("requests", "requests", "pip")));
            rig.ViewModel.AutomationPrompts.ShowOverride = prompt =>
            {
                rig.Prompts.Add(prompt);
                prompt.PostponeCommand.Execute(null);
            };

            RunAutoUpdate(rig);

            Assert.Single(rig.Prompts);
            Assert.Equal(RowInstallState.Idle, AutoRow(rig, "requests").InstallState);
            Assert.Empty(rig.Messages);
        });
    }

    /// <summary>Ask mode "Install now" installs the listed rows the normal way.</summary>
    [Fact]
    public void Ask_mode_install_now_installs_the_listed_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(AutomationMode.Ask, BackgroundRoute.InProcess, new OneShotSource("pip", Item("requests", "requests", "pip")));
            rig.ViewModel.AutomationPrompts.ShowOverride = prompt =>
            {
                var line = Assert.Single(prompt.Lines);
                Assert.Equal("requests", line.Name);
                Assert.Equal("1.0 → 2.0", line.Detail);
                prompt.AcceptCommand.Execute(null);
            };

            RunAutoUpdate(rig);

            var row = AutoRow(rig, "requests");
            WaitUntilRowIsDone(row);
            Assert.Equal(RowInstallState.Succeeded, row.InstallState);
        });
    }

    /// <summary>Ask mode "Open app" ticks exactly the listed rows and asks the host to show the window.</summary>
    [Fact]
    public void Ask_mode_open_app_selects_the_listed_rows_and_raises_the_request()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(
                AutomationMode.Ask, BackgroundRoute.InProcess,
                new OneShotSource("pip", Item("requests", "requests", "pip"), Item("flask", "flask", "pip")));
            rig.Settings.Current.Automation.Update.OnlyListed = true;
            rig.Settings.Current.Automation.Update.ListedKeys.Add("pip:requests");
            var opened = 0;
            rig.ViewModel.OpenAppRequested += () => opened++;
            rig.ViewModel.AutomationPrompts.ShowOverride = prompt => prompt.OpenAppCommand.Execute(null);

            RunAutoUpdate(rig);

            Assert.Equal(1, opened);
            Assert.Equal(["requests"], rig.ViewModel.Updates.Where(row => row.IsSelected).Select(row => row.Item.Id).ToList());
            Assert.Equal(RowInstallState.Idle, AutoRow(rig, "requests").InstallState);
        });
    }

    /// <summary>A package the user excluded and one off the list in "only listed" mode are never installed.</summary>
    [Fact]
    public void Excluded_and_unlisted_packages_are_never_installed_automatically()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(
                AutomationMode.Automatic, BackgroundRoute.InProcess,
                new OneShotSource("pip", Item("requests", "requests", "pip"), Item("flask", "flask", "pip"), Item("numpy", "numpy", "pip")));
            rig.Settings.Current.Automation.Update.ExcludedKeys.Add("pip:flask");
            rig.Settings.Current.Automation.Update.OnlyListed = true;
            rig.Settings.Current.Automation.Update.ListedKeys.AddRange(["pip:requests", "pip:flask"]);

            RunAutoUpdate(rig);

            Assert.Equal(RowInstallState.Succeeded, AutoRow(rig, "requests").InstallState);
            Assert.Equal(RowInstallState.Idle, AutoRow(rig, "flask").InstallState);
            Assert.Equal(RowInstallState.Idle, AutoRow(rig, "numpy").InstallState);
        });
    }

    /// <summary>A job that is switched off does nothing at all, not even a scan.</summary>
    [Fact]
    public void A_disabled_run_does_nothing()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(AutomationMode.Automatic, BackgroundRoute.InProcess, new OneShotSource("pip", Item("requests", "requests", "pip")));
            rig.Settings.Current.Automation.Update.Enabled = false;

            RunAutoUpdate(rig);

            Assert.Empty(rig.ViewModel.Updates);
        });
    }

    /// <summary>The row menu keeps the two lists apart: listing a package lifts its "never", and the other way round.</summary>
    [Fact]
    public void The_row_toggles_keep_the_listed_and_never_lists_apart()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(AutomationMode.Automatic, BackgroundRoute.InProcess, new OneShotSource("pip", Item("requests", "requests", "pip")));
            var actions = (ViewModels.Main.IRowActions)rig.ViewModel;
            var row = new UpdateRowViewModel(Item("requests", "requests", "pip"));
            var update = rig.Settings.Current.Automation.Update;

            actions.ToggleAutoUpdateNever(row);
            Assert.True(actions.IsAutoUpdateNever(row));
            Assert.False(actions.IsAutoUpdateListed(row));

            actions.ToggleAutoUpdateListed(row);
            Assert.True(actions.IsAutoUpdateListed(row));
            Assert.False(actions.IsAutoUpdateNever(row));
            Assert.Equal(["pip:requests"], update.ListedKeys);
            Assert.Empty(update.ExcludedKeys);

            actions.ToggleAutoUpdateListed(row);
            Assert.Empty(update.ListedKeys);
        });
    }

    /// <summary>The run with an admin row it could not run opens one "admin parts skipped" window; "Give admin rights now" installs exactly that row through the normal prompt, dismissing installs nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Skipped_admin_rows_open_one_window_and_the_grant_runs_exactly_them(bool grant)
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(
                AutomationMode.Automatic, BackgroundRoute.InProcess,
                new OneShotSource("pip", Item("requests", "requests", "pip")),
                new OneShotSource("winget", Item("Vendor.Admin", "Admin tool", "winget"), Item("Vendor.Other", "Other tool", "winget")));
            rig.ViewModel.AdminSkippedHandler = null;
            var started = 0;
            var routeDuringStart = false;
            rig.Host.EnsureStartedOverrideForTest = _ =>
            {
                started++;
                routeDuringStart |= rig.Host.ServiceRoute is not null;
                return Task.FromResult(true);
            };

            AutomationPromptViewModel? shown = null;
            rig.ViewModel.AutomationPrompts.ShowOverride = prompt =>
            {
                shown = prompt;
                Assert.Equal(PromptKind.AdminSkipped, prompt.Kind);
                Assert.Equal(["Admin tool", "Other tool"], prompt.Lines.Select(line => line.Name).Order().ToList());
                if (grant)
                    prompt.AcceptCommand.Execute(null);
                else
                    prompt.PostponeCommand.Execute(null);
            };

            RunAutoUpdate(rig);

            Assert.NotNull(shown);
            Assert.Equal(RowInstallState.Succeeded, AutoRow(rig, "requests").InstallState);
            if (grant)
            {
                Assert.True(started >= 1, "The user's grant never asked for the worker.");
                Assert.False(routeDuringStart, "The grant must raise the Windows prompt, not use the service route.");
                Assert.NotEqual(RowInstallState.Idle, AutoRow(rig, "Vendor.Admin").InstallState);
                Assert.NotEqual(RowInstallState.Idle, AutoRow(rig, "Vendor.Other").InstallState);
            }
            else
            {
                Assert.Equal(0, started);
                Assert.Equal(RowInstallState.Idle, AutoRow(rig, "Vendor.Admin").InstallState);
                Assert.Equal(RowInstallState.Idle, AutoRow(rig, "Vendor.Other").InstallState);
            }
        });
    }

    /// <summary>A declined Windows prompt runs nothing and opens no second window.</summary>
    [Fact]
    public void A_declined_prompt_runs_nothing_and_asks_only_once()
    {
        WpfHarness.OnUiThread(() =>
        {
            var rig = CreateAutoRig(
                AutomationMode.Automatic, BackgroundRoute.InProcess,
                new OneShotSource("winget", Item("Vendor.Admin", "Admin tool", "winget")));
            rig.ViewModel.AdminSkippedHandler = null;
            rig.Host.EnsureStartedOverrideForTest = _ => Task.FromResult(false);
            var windows = 0;
            rig.ViewModel.AutomationPrompts.ShowOverride = prompt =>
            {
                windows++;
                prompt.AcceptCommand.Execute(null);
            };

            RunAutoUpdate(rig);

            Assert.Equal(1, windows);
            Assert.Equal(RowInstallState.Idle, AutoRow(rig, "Vendor.Admin").InstallState);
        });
    }

    private static void WaitUntilRowIsDone(UpdateRowViewModel row)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (row.InstallState is RowInstallState.Queued or RowInstallState.Running or RowInstallState.Idle && DateTime.UtcNow < deadline)
            Pump(Task.Delay(20));
    }
}

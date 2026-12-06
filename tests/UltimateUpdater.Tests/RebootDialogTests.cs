using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>
/// One collected restart prompt at the end of a batch, never per row and never mid-batch.
/// <see cref="MainViewModel.ShowRebootDialogIfNeeded"/> is called directly (see its own doc comment) since
/// <see cref="MockUpdateSource"/> has no way to report <c>RebootRequired</c> through a real batch run, and
/// <see cref="MainViewModel.MainWindowVisibleOverride"/> stands in for a real window (constructing one
/// against the shared test-process <c>Application</c> proved unsafe, see that seam's own doc comment).
/// </summary>
[Collection("wpf")]
[Trait("Layer", "UI")]
public class RebootDialogTests
{
    /// <summary>A fresh settings folder inside the suite's throwaway data folder, which is deleted when the
    /// test process exits, so no run leaves folders behind in the user's temp folder.</summary>
    private static string ScratchFolder(string prefix) =>
        Directory.CreateDirectory(Path.Combine(AppPaths.DataDirectory, prefix + Guid.NewGuid().ToString("N"))).FullName;

    private static MainViewModel Create()
    {
        var logging = new LoggingService();
        var settings = new SettingsService(logging, Path.Combine(
            ScratchFolder("wu-reboot-test-"), "settings.json"));
        settings.Current.Ui.Language = "en";

        var sources = MockUpdateSource.CreateAll();
        var history = new HistoryService(logging);

        return new MainViewModel(
            settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
            new IconCacheService(logging), new InstallQueue(sources, settings, history, logging), history,
            new AutostartService(logging), new NotificationService(settings, logging),
            new Services.SelfUpdate.SelfUpdateService(
                new System.Net.Http.HttpClient(), logging, new Services.SelfUpdate.PublicUpdateChannel(logging)),
            sources);
    }

    [Fact]
    public void The_names_are_collected_regardless_of_window_visibility()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            viewModel.MainWindowVisibleOverride = () => false;
            viewModel.ShowRebootDialogIfNeeded(["Git", "Node.js"]);

            Assert.Equal(["Git", "Node.js"], viewModel.RebootRequestedBy);
        });
    }

    /// <summary>Hidden to tray: the dialog seam must never fire (nobody is watching for it), the
    /// balloon-equivalent notification is what carries the news instead.</summary>
    [Fact]
    public void A_hidden_window_means_no_dialog_and_a_notification_instead()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            viewModel.MainWindowVisibleOverride = () => false;

            var dialogShown = false;
            viewModel.RebootDialogOverride = _ => { dialogShown = true; return false; };

            var notified = false;
            var handler = new Action<string, string>((_, _) => notified = true);
            var notifications = GetNotificationService(viewModel);
            notifications.NotificationRequested += handler;
            try
            {
                viewModel.ShowRebootDialogIfNeeded(["Git"]);
            }
            finally
            {
                notifications.NotificationRequested -= handler;
            }

            Assert.False(dialogShown);
            Assert.True(notified);
        });
    }

    /// <summary>A visible window: the dialog seam fires with exactly the names collected, and its answer
    /// (here, "later") is read back without starting a real restart.</summary>
    [Fact]
    public void A_visible_window_shows_the_dialog_with_every_collected_name()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            viewModel.MainWindowVisibleOverride = () => true;

            IReadOnlyList<string>? seen = null;
            viewModel.RebootDialogOverride = names => { seen = names; return false; };

            viewModel.ShowRebootDialogIfNeeded(["Git", "Node.js", "7-Zip"]);

            Assert.Equal(["Git", "Node.js", "7-Zip"], seen);
        });
    }

    /// <summary>"Restart now" no longer starts the restart itself: it opens the countdown, with every package name as the reason.</summary>
    [Fact]
    public void Restart_now_opens_the_countdown_with_the_package_names()
    {
        var before = PowerActionPrompt.PromptOverride;
        try
        {
            WpfHarness.OnUiThread(() =>
            {
                var calls = new List<(PowerAction Action, string Reason)>();
                PowerActionPrompt.PromptOverride = (action, reason, _) =>
                {
                    calls.Add((action, reason));
                    return Task.FromResult(false);
                };

                var viewModel = Create();
                viewModel.MainWindowVisibleOverride = () => true;
                viewModel.RebootDialogOverride = _ => true;

                viewModel.ShowRebootDialogIfNeeded(["Git", "Node.js"]);

                Assert.Equal([(PowerAction.Restart, "Git, Node.js")], calls);
            });
        }
        finally
        {
            PowerActionPrompt.PromptOverride = before;
        }
    }

    /// <summary>Cancelling the countdown leaves the restart banner exactly as it was.</summary>
    [Fact]
    public void Cancelled_countdown_keeps_the_reboot_notice()
    {
        var before = PowerActionPrompt.PromptOverride;
        try
        {
            WpfHarness.OnUiThread(() =>
            {
                PowerActionPrompt.PromptOverride = (_, _, _) => Task.FromResult(false);

                var viewModel = Create();
                viewModel.MainWindowVisibleOverride = () => true;
                viewModel.RebootDialogOverride = _ => true;
                viewModel.ShowRebootNotice(1);
                var infoBefore = viewModel.RebootInfoText;

                viewModel.ShowRebootDialogIfNeeded(["Git"]);

                Assert.True(viewModel.RebootRequiredNotice);
                Assert.Equal(infoBefore, viewModel.RebootInfoText);
                Assert.NotEmpty(viewModel.RebootInfoText);
            });
        }
        finally
        {
            PowerActionPrompt.PromptOverride = before;
        }
    }

    private static NotificationService GetNotificationService(MainViewModel viewModel)
    {
        var field = typeof(MainViewModel).GetField("_notifications",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        return (NotificationService)field.GetValue(viewModel)!;
    }

    /// <summary>
    /// The VM's own "install all" run put both windowsupdate mock rows (a Defender KB and a
    /// Windows KB, same source, same sourceId, both reboot-required) through ONE real batch (select all,
    /// one InstallSelected click) and got TWO restart dialogs instead of one. This drives the real
    /// MainViewModel/InstallQueue path (not the direct-call seam the tests above use) with --mock-sources'
    /// own isMockSession flag (App.xaml.cs), the same flag the VM run itself was started with, and counts
    /// how many times the dialog seam actually fires.
    /// </summary>
    [Fact]
    public void A_single_select_all_install_batch_shows_one_dialog_for_both_reboot_rows()
    {
        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(
                ScratchFolder("wu-reboot-batch-test-"), "settings.json"));
            settings.Current.Ui.Language = "en";

            // Only the reboot-requiring source, so the batch has nothing else to wait on.
            var sources = MockUpdateSource.CreateAll().Where(s => s.Id == "windowsupdate").ToList();
            var history = new HistoryService(logging);
            var installQueue = new InstallQueue(sources, settings, history, logging, isMockSession: true);

            var viewModel = new MainViewModel(
                settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
                new IconCacheService(logging), installQueue, history,
                new AutostartService(logging), new NotificationService(settings, logging),
                new Services.SelfUpdate.SelfUpdateService(
                    new System.Net.Http.HttpClient(), logging, new Services.SelfUpdate.PublicUpdateChannel(logging)),
                sources)
            {
                MainWindowVisibleOverride = () => true,
            };

            var dialogCalls = new List<IReadOnlyList<string>>();
            viewModel.RebootDialogOverride = names =>
            {
                dialogCalls.Add(names);
                return false;
            };

            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            Assert.Equal(2, viewModel.Updates.Count);

            // Both mock rows are critical, so a fresh scan pre-selects them on its own
            // (Settings.Install.PreselectCritical, on by default) - no separate "select all" click needed,
            // and the batch below is exactly what a real "install all" run puts through in one go.
            Assert.All(viewModel.Updates, r => Assert.True(r.IsSelected));

            viewModel.InstallSelectedCommand.Execute(null);

            // The install loop itself is fire-and-forget (Background.Run); wait for it on the real
            // dispatcher rather than the enqueue step alone, which returns long before either row finishes.
            Pump(WaitForFullInstallCycleAsync(viewModel, TimeSpan.FromSeconds(10)));

            Assert.All(viewModel.Updates, r => Assert.Equal(RowInstallState.Succeeded, r.InstallState));
            Assert.Single(dialogCalls);
            Assert.Equal(2, dialogCalls[0].Count);
        });
    }

    /// <summary>
    /// Same as above but with the FULL --mock-sources roster (matching the VM run exactly): the winget
    /// rows land in MainViewModel's own admin-classified set alongside the two windowsupdate rows (both
    /// use the static <c>InstallQueue.NeedsElevation</c> check), while the pip rows land in its user-scope
    /// set - RunInstallLoopAsync fires TWO concurrent <c>InstallQueue.RunAsync</c> calls for one batch
    ///. This is the "sub-batch" split the plan item's own Umsetzung note calls out as a
    /// suspect; if that split were what causes the extra dialog, this test would show more than one.
    /// </summary>
    [Fact]
    public void A_mixed_admin_and_user_scope_batch_still_shows_one_dialog()
    {
        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(
                ScratchFolder("wu-reboot-mixed-test-"), "settings.json"));
            settings.Current.Ui.Language = "en";

            var sources = MockUpdateSource.CreateAll();
            var history = new HistoryService(logging);
            var installQueue = new InstallQueue(sources, settings, history, logging, isMockSession: true);

            var viewModel = new MainViewModel(
                settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
                new IconCacheService(logging), installQueue, history,
                new AutostartService(logging), new NotificationService(settings, logging),
                new Services.SelfUpdate.SelfUpdateService(
                    new System.Net.Http.HttpClient(), logging, new Services.SelfUpdate.PublicUpdateChannel(logging)),
                sources)
            {
                MainWindowVisibleOverride = () => true,
            };

            var dialogCalls = new List<IReadOnlyList<string>>();
            viewModel.RebootDialogOverride = names =>
            {
                dialogCalls.Add(names);
                return false;
            };

            Pump(viewModel.ScanCommand.ExecuteAsync(null));

            // winget (4) + windowsupdate (2) + pip (2) = 8 installable rows; npm is empty, scoop fails,
            // steam/msstore/battlenet are Tier C (CanInstall false, never selected).
            var installable = viewModel.UpdatesView.Cast<UpdateRowViewModel>().Where(u => u.CanInstall).ToList();
            Assert.Equal(8, installable.Count);
            foreach (var row in installable.Where(r => !r.IsSelected))
                row.IsSelected = true;

            viewModel.InstallSelectedCommand.Execute(null);

            Pump(WaitForFullInstallCycleAsync(viewModel, TimeSpan.FromSeconds(15)));

            var rebootRows = viewModel.Updates.Where(r => r.NeedsReboot).ToList();
            Assert.Equal(2, rebootRows.Count);
            Assert.Single(dialogCalls);
            Assert.Equal(2, dialogCalls[0].Count);
        });
    }

    /// <summary>
    /// This fix's other own interaction shape: two per-row Installieren clicks, the second issued only
    /// once the first row's own install has fully finished (and its own solo dialog already fired). Locks
    /// in that this is legitimately TWO batches by the current "once per batch" rule (_installActivityRunning
    /// has already gone back to false by the time the second click lands), distinct from the two tests
    /// above, which prove a single batch (select-all-then-install, admin+user-scope mixed) always still
    /// shows exactly one dialog with every collected name.
    /// </summary>
    [Fact]
    public void Two_sequential_non_overlapping_row_clicks_are_two_separate_batches_by_design()
    {
        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(
                ScratchFolder("wu-reboot-sequential-test-"), "settings.json"));
            settings.Current.Ui.Language = "en";

            var sources = MockUpdateSource.CreateAll().Where(s => s.Id == "windowsupdate").ToList();
            var history = new HistoryService(logging);
            var installQueue = new InstallQueue(sources, settings, history, logging, isMockSession: true);

            var viewModel = new MainViewModel(
                settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
                new IconCacheService(logging), installQueue, history,
                new AutostartService(logging), new NotificationService(settings, logging),
                new Services.SelfUpdate.SelfUpdateService(
                    new System.Net.Http.HttpClient(), logging, new Services.SelfUpdate.PublicUpdateChannel(logging)),
                sources)
            {
                MainWindowVisibleOverride = () => true,
            };

            var dialogCalls = new List<IReadOnlyList<string>>();
            viewModel.RebootDialogOverride = names =>
            {
                dialogCalls.Add(names);
                return false;
            };

            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            var rowA = viewModel.Updates[0];
            var rowB = viewModel.Updates[1];

            ((IRowActions)viewModel).InstallSingle(rowA);
            Pump(WaitForFullInstallCycleAsync(viewModel, TimeSpan.FromSeconds(10)));
            Assert.Single(dialogCalls);

            ((IRowActions)viewModel).InstallSingle(rowB);
            Pump(WaitForFullInstallCycleAsync(viewModel, TimeSpan.FromSeconds(10)));

            // Two dialogs, one per row - each one's own solo click, fully finished before the next
            // started. Not the bug the plan item describes (that is a SINGLE batch showing two), but the
            // shape the VM run may actually have driven if it clicked Installieren per row rather than
            // using select-all.
            Assert.Equal(2, dialogCalls.Count);
        });
    }

    /// <summary>A takeover run keeps the finished batch's rows in the strip, so the next batch's end sees
    /// the same restart request again: it must not raise a second dialog or balloon for it.</summary>
    [Fact]
    public void A_restart_request_already_announced_is_not_announced_again()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            viewModel.MainWindowVisibleOverride = () => true;
            var dialogCalls = new List<IReadOnlyList<string>>();
            viewModel.RebootDialogOverride = names => { dialogCalls.Add(names); return false; };

            var row = new UpdateRowViewModel(new UpdateItem
            {
                Id = "kb1", SourceId = "windowsupdate", Category = UpdateCategory.Software, Name = "KB1",
                InstalledVersion = "1", AvailableVersion = "2",
            });
            row.ApplyInstallStatus(new InstallItemStatus("windowsupdate", "kb1", 100, null, true, null) { RebootRequired = true });
            Assert.True(row.NeedsReboot);

            viewModel.InstallBatch.Add(row);
            Invoke(viewModel, "ReportRebootsFor", viewModel.InstallBatch);
            Invoke(viewModel, "ReportRebootsFor", viewModel.InstallBatch);

            Assert.Single(dialogCalls);
            Assert.True(viewModel.RebootRequiredNotice);
        });
    }

    /// <summary>A solo activity (uninstall, reinstall's install, downgrade, interactive retry) ends outside
    /// the batch loop; its restart request used to stay a small badge on the row.</summary>
    [Fact]
    public void A_solo_activity_that_needs_a_restart_raises_the_dialog()
    {
        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(
                ScratchFolder("wu-reboot-solo-test-"), "settings.json"));
            settings.Current.Ui.Language = "en";
            var sources = new List<IUpdateSource> { new RebootingUninstallSource() };
            var history = new HistoryService(logging);
            var installQueue = new InstallQueue(sources, settings, history, logging);
            var viewModel = new MainViewModel(
                settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
                new IconCacheService(logging), installQueue, history,
                new AutostartService(logging), new NotificationService(settings, logging),
                new Services.SelfUpdate.SelfUpdateService(
                    new System.Net.Http.HttpClient(), logging, new Services.SelfUpdate.PublicUpdateChannel(logging)),
                sources)
            {
                MainWindowVisibleOverride = () => true,
            };
            var dialogCalls = new List<IReadOnlyList<string>>();
            viewModel.RebootDialogOverride = names => { dialogCalls.Add(names); return false; };

            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            var row = viewModel.Updates[0];

            var run = (Task)typeof(MainViewModel).GetMethod("RunSingleRowActionAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(viewModel, [row, InstallAction.Uninstall, null])!;
            Pump(run);

            Assert.True(row.NeedsReboot);
            Assert.Single(dialogCalls);
            Assert.True(viewModel.RebootRequiredNotice);
        });
    }

    /// <summary>A side uninstall ends while a batch still owns the install machinery: the restart dialog (whose
    /// "Restart now" runs shutdown) must wait for the batch's end, and the request must not be lost.</summary>
    [Fact]
    public void A_side_uninstall_that_needs_a_restart_waits_for_the_running_batch_to_end()
    {
        WpfHarness.OnUiThread(() =>
        {
            var logging = new LoggingService();
            var settings = new SettingsService(logging, Path.Combine(
                ScratchFolder("wu-reboot-side-test-"), "settings.json"));
            settings.Current.Ui.Language = "en";
            var sources = new List<IUpdateSource> { new RebootingUninstallSource() };
            var history = new HistoryService(logging);
            var installQueue = new InstallQueue(sources, settings, history, logging);
            var viewModel = new MainViewModel(
                settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
                new IconCacheService(logging), installQueue, history,
                new AutostartService(logging), new NotificationService(settings, logging),
                new Services.SelfUpdate.SelfUpdateService(
                    new System.Net.Http.HttpClient(), logging, new Services.SelfUpdate.PublicUpdateChannel(logging)),
                sources)
            {
                MainWindowVisibleOverride = () => true,
            };
            var dialogCalls = new List<IReadOnlyList<string>>();
            viewModel.RebootDialogOverride = names => { dialogCalls.Add(names); return false; };

            Pump(viewModel.ScanCommand.ExecuteAsync(null));
            var row = viewModel.Updates[0];

            // A batch owns the shared machinery, so the uninstall runs beside it as a side run.
            var activity = typeof(MainViewModel).GetField("_installActivityRunning",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            activity.SetValue(viewModel, true);

            var run = (Task)typeof(MainViewModel).GetMethod("RunSingleRowActionAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .Invoke(viewModel, [row, InstallAction.Uninstall, null])!;
            Pump(run);

            Assert.True(row.NeedsReboot);
            Assert.Empty(dialogCalls);
            Assert.True(viewModel.RebootRequiredNotice);

            // The batch ends: its own report now carries the held request.
            activity.SetValue(viewModel, false);
            Invoke(viewModel, "ReportRebootsFor", viewModel.InstallBatch);

            Assert.Single(dialogCalls);
            Assert.Equal([row.Name], dialogCalls[0]);
        });
    }

    /// <summary>One row whose uninstall ends asking for a restart.</summary>
    private sealed class RebootingUninstallSource : IUpdateSource
    {
        public string Id => "rebootsrc";

        public UpdateCategory Category => UpdateCategory.Software;

        public SourceTier Tier => SourceTier.A;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public async IAsyncEnumerable<UpdateItem> ScanAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            yield return new UpdateItem
            {
                Id = "pkg", SourceId = Id, Category = Category, Name = "Pkg",
                InstalledVersion = "1", AvailableVersion = "2",
            };
            await Task.CompletedTask;
        }

        public Task InstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public bool CanUninstall(UpdateItem item) => true;

        public async Task UninstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken)
        {
            progress.Report(new InstallProgress { PercentComplete = 100, StatusText = item.Name, RebootRequired = true });

            // A real tool takes time after its last line; the progress callback is posted to the UI thread
            // and only a source that actually yields lets it run before the activity ends.
            await Task.Delay(50, cancellationToken);
        }
    }

    private static void Invoke(MainViewModel viewModel, string method, params object[] args) =>
        typeof(MainViewModel).GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(viewModel, args);

    private static void Pump(Task task)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = task.ContinueWith(
            _ => frame.Continue = false,
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.FromCurrentSynchronizationContext());
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition was never met.");

            await Task.Delay(20);
        }
    }

    /// <summary>
    /// Waits for a whole install click to run its course: blocker detection takes its process snapshot off
    /// the UI thread now, so <c>IsInstalling</c> can still read false for a moment right after the click,
    /// and polling for "not installing" alone could read that gap as already finished. This instead waits
    /// for the flag to have been seen true at some point, then waits for it to go false again.
    /// </summary>
    private static async Task WaitForFullInstallCycleAsync(MainViewModel viewModel, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        var seenRunning = false;
        while (true)
        {
            if (viewModel.IsInstalling)
                seenRunning = true;
            else if (seenRunning)
                return;

            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("The install never started, or never finished.");

            await Task.Delay(2);
        }
    }

    /// <summary>
    /// One real batch over a single mock source with the "when done" choice set, every row selected.
    /// Returns what the countdown was asked for and how often the restart dialog came up; the prompt itself
    /// never opens (the override answers "cancelled").
    /// </summary>
    private static (MainViewModel ViewModel, List<(PowerAction Action, string Reason)> Prompts, int RebootDialogs) RunBatch(string sourceId, AfterRunChoice choice)
    {
        var before = PowerActionPrompt.PromptOverride;
        var prompts = new List<(PowerAction Action, string Reason)>();
        var rebootDialogs = 0;
        MainViewModel? viewModel = null;
        try
        {
            PowerActionPrompt.PromptOverride = (action, reason, _) =>
            {
                prompts.Add((action, reason));
                return Task.FromResult(false);
            };

            WpfHarness.OnUiThread(() =>
            {
                var logging = new LoggingService();
                var settings = new SettingsService(logging, Path.Combine(
                    ScratchFolder("wu-afterrun-test-"), "settings.json"));
                settings.Current.Ui.Language = "en";

                var sources = MockUpdateSource.CreateAll().Where(s => s.Id == sourceId).ToList();
                var history = new HistoryService(logging);
                var installQueue = new InstallQueue(sources, settings, history, logging, isMockSession: true);

                viewModel = new MainViewModel(
                    settings, logging, new ThemeService(), new ScanOrchestrator(sources, logging),
                    new IconCacheService(logging), installQueue, history,
                    new AutostartService(logging), new NotificationService(settings, logging),
                    new Services.SelfUpdate.SelfUpdateService(
                        new System.Net.Http.HttpClient(), logging, new Services.SelfUpdate.PublicUpdateChannel(logging)),
                    sources)
                {
                    MainWindowVisibleOverride = () => true,
                };
                viewModel.RebootDialogOverride = _ =>
                {
                    rebootDialogs++;
                    return false;
                };
                // A program of a mock row can really be open on the test machine (git.exe while builds run):
                // "try anyway" keeps the run independent of the host, and no pre-flight window ever shows.
                viewModel.InstallPreflightOverride = preflight =>
                {
                    if (!preflight.HasBlockers)
                        return true;
                    preflight.StartTryingAnywayCommand.Execute(null);
                    return preflight.Started;
                };

                Pump(viewModel.ScanCommand.ExecuteAsync(null));
                Assert.NotEmpty(viewModel.Updates);
                // Git's row ends Cancelled whenever a Git shell runs on the test machine (those are never closed),
                // which would make every after-run outcome depend on the host.
                foreach (var row in viewModel.Updates)
                    row.IsSelected = row.Name != "Git";

                viewModel.AfterRunAction = choice;
                viewModel.InstallSelectedCommand.Execute(null);
                Pump(WaitForFullInstallCycleAsync(viewModel, TimeSpan.FromSeconds(30)));
            });
        }
        finally
        {
            PowerActionPrompt.PromptOverride = before;
        }

        return (viewModel!, prompts, rebootDialogs);
    }

    [Fact]
    public void Shutdown_after_a_clean_run_opens_the_countdown()
    {
        var (viewModel, prompts, rebootDialogs) = RunBatch("windowsupdate", AfterRunChoice.Shutdown);

        Assert.Equal([(PowerAction.Shutdown, "2 updates finished")], prompts);
        Assert.Equal(0, rebootDialogs);
        Assert.Equal(AfterRunChoice.Nothing, viewModel.AfterRunAction);
        Assert.False(viewModel.HasAfterRunNote);
    }

    [Fact]
    public void Failure_skips_the_power_action_and_shows_the_note()
    {
        var (viewModel, prompts, _) = RunBatch("pip", AfterRunChoice.Shutdown);

        Assert.Empty(prompts);
        Assert.True(viewModel.HasAfterRunNote);
        Assert.Equal(viewModel.Loc["AfterRunSkipped"], viewModel.AfterRunNote);
    }

    [Fact]
    public void Restart_if_needed_without_a_restart_request_does_nothing()
    {
        var (viewModel, prompts, _) = RunBatch("winget", AfterRunChoice.RestartIfNeeded);

        Assert.All(viewModel.Updates, r => Assert.False(r.NeedsReboot));
        Assert.Empty(prompts);
        Assert.False(viewModel.HasAfterRunNote,
            string.Join(", ", viewModel.Updates.Select(r => $"{r.Name}: {r.InstallState}")));
    }

    [Fact]
    public void Restart_if_needed_with_a_restart_request_opens_the_countdown_instead_of_the_dialog()
    {
        var (_, prompts, rebootDialogs) = RunBatch("windowsupdate", AfterRunChoice.RestartIfNeeded);

        var prompt = Assert.Single(prompts);
        Assert.Equal(PowerAction.Restart, prompt.Action);
        Assert.Equal(0, rebootDialogs);
    }

    [Theory]
    [InlineData("windowsupdate")]
    [InlineData("pip")]
    public void Choice_resets_after_every_run(string sourceId)
    {
        var (viewModel, _, _) = RunBatch(sourceId, AfterRunChoice.Shutdown);

        Assert.Equal(AfterRunChoice.Nothing, viewModel.AfterRunAction);
        Assert.Equal(0, viewModel.AfterRunIndex);
    }
}

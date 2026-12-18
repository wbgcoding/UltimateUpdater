#if DEBUG
using System.IO;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;
using UltimateUpdater.ViewModels.Cleanup;
using UltimateUpdater.Views.Cleanup;

namespace UltimateUpdater.Review;

internal static partial class ReviewCatalog
{
    private const string CleanupArea = "cleanup";

    private static void AddCleanup(List<ReviewSurface> list)
    {
        Add(list, "cleanup.choosing", CleanupArea, "Cleanup window before anything is measured", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.Zero, null)));

        Add(list, "cleanup.measured", CleanupArea, "Cleanup window after the measurement, sizes shown", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.Zero, async viewModel => await viewModel.PrescanAsync())));

        // The strip above the list and the buttons top right (earlier cleanups), with one earlier run so the history button is there.
        Add(list, "cleanup.toolbar", CleanupArea, "Cleanup window with its toolbar row and title row buttons", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.Zero, async viewModel => await viewModel.PrescanAsync(), history =>
                history.Append(new CleanupHistoryEntry
                {
                    Timestamp = DateTimeOffset.Now.AddHours(-3), FreedBytes = 2_400_000_000,
                    Areas = [new CleanupHistoryArea { Id = "user-temp", TitleKey = "CleanupUserTemp", FreedBytes = 2_400_000_000 }],
                }))));

        // The dot legend in the toolbar row above the list, over a finished scan so every level has rows below it.
        Add(list, "cleanup.legend", CleanupArea, "Cleanup window with the risk dot legend above the list", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.Zero, async viewModel => await viewModel.PrescanAsync())));

        // The profile picker with a saved profile chosen and one row unticked on top of it, so the save button shows.
        Add(list, "cleanup.profiles", CleanupArea, "Cleanup window with the profile picker and its save button", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.Zero, async viewModel =>
            {
                await viewModel.PrescanAsync();
                if (viewModel.Items.FirstOrDefault(i => i.IsSelected) is { } first)
                    first.IsSelected = false;

                viewModel.SaveSelectionAs("Weekly");
                if (viewModel.Items.LastOrDefault(i => i.IsSelected) is { } last)
                    last.IsSelected = false;
            })));

        // A search on, a chip lit, and a ticked area out of sight: the scope hint sits beside the Clean button.
        Add(list, "cleanup.filtered", CleanupArea, "Cleanup window with a search and a chip on, and the scope hint beside the Clean button", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.Zero, async viewModel =>
            {
                await viewModel.PrescanAsync();
                viewModel.SearchText = "cache";
                viewModel.OnlyFound = true;
            })));

        // The selection menu next to the profile picker, open.
        Add(list, "cleanup.selectmenu", CleanupArea, "Cleanup window with the selection menu open", s =>
        {
            ReviewScene? scene = null;
            scene = CleanupScene(s, TimeSpan.Zero, async viewModel =>
            {
                await viewModel.PrescanAsync();
                await ReviewPump.SettleAsync();
                var button = ((CleanupWindow)scene!.Window).CleanupProfilePickerControl.CleanupSelectMenuButton;
                OpenMenu(scene, "menu", button.Flyout as System.Windows.Controls.ContextMenu ?? throw new InvalidOperationException("The selection button has no menu."), button);
            });
            return Task.FromResult(scene);
        });

        // A ticked Considered row and a ticked Risky row: the consequence line with its dot sits under their descriptions.
        Add(list, "cleanup.consequence", CleanupArea, "Cleanup window with the consequence line under ticked yellow and red rows", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.Zero, async viewModel =>
            {
                await viewModel.PrescanAsync();
                foreach (var level in new[] { CleanupRiskLevel.Considered, CleanupRiskLevel.Risky })
                {
                    if (viewModel.Items.FirstOrDefault(i => i.Target.RiskLevel == level && !string.IsNullOrWhiteSpace(i.ConsequenceText)) is { } row)
                        row.IsSelected = true;
                }
            })));

        // Two installed browsers (made up: the review machine has none) with cookies ticked: the section header carries the login warning.
        Add(list, "cleanup.browser", CleanupArea, "Cleanup window with the browser section open and cookies ticked, showing the login warning", s =>
        {
            CleanupCatalog.BrowsersForTest.Value =
            [
                new InstalledBrowser("edge", "Microsoft Edge", BrowserFamily.Chromium, ["msedge"],
                    [new BrowserProfile("Default", @"C:\Review\Edge\Default", @"C:\Review\Edge\Default")]),
                new InstalledBrowser("firefox", "Firefox", BrowserFamily.Firefox, ["firefox"],
                    [new BrowserProfile("default-release", @"C:\Review\Firefox\default-release", null)]),
            ];
            try
            {
                return Task.FromResult(CleanupScene(s, TimeSpan.Zero, async viewModel =>
                {
                    await viewModel.PrescanAsync();
                    foreach (var item in viewModel.Items)
                        item.IsSelected = item.Target.Kind == CleanupKind.BrowserData && item.Target.Browser?.Kind == BrowserDataKind.Cookies;

                    if (viewModel.Groups.FirstOrDefault(g => g.Key == CleanupGroupKey.Browser) is { } group)
                        group.IsExpanded = true;
                }));
            }
            finally
            {
                CleanupCatalog.BrowsersForTest.Value = null;
            }
        });

        Add(list, "cleanup.cleaning", CleanupArea, "Cleanup run in progress", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.FromSeconds(4), async viewModel =>
            {
                await viewModel.PrescanAsync();
                _ = viewModel.RunCleanupAsync();
                await WaitUntilAsync(() => viewModel.IsCleaning, 15);
                await Task.Delay(1500);
            })));

        // A burst of the ring box (one PNG every 125 ms) from the confirm to well past the end, with a hold in the middle: the only way to see motion in stills.
        Add(list, "cleanup.run-frames", CleanupArea, "Cleanup run as a burst of ring frames: start, hold, resume, finish", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.FromMilliseconds(1400), async viewModel =>
            {
                await viewModel.PrescanAsync();
                var window = System.Windows.Application.Current.Windows.OfType<CleanupWindow>().Last();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var frame = 0;

                async Task ShootAsync(int count)
                {
                    for (var i = 0; i < count; i++)
                    {
                        ReviewCapture.Save(window, Path.Combine(s.OutDirectory, $"cleanup.run-frames.{frame++:D3}-{clock.ElapsedMilliseconds:D5}ms.{s.FrameSuffix}.png"), ReviewCapture.FallbackBackground(window));
                        await Task.Delay(125);
                    }
                }

                await ShootAsync(2);
                var run = viewModel.RunCleanupAsync();
                await ShootAsync(14);
                viewModel.TogglePauseCommand.Execute(null);
                await ShootAsync(5);
                viewModel.TogglePauseCommand.Execute(null);
                var guard = clock.ElapsedMilliseconds;
                while (!viewModel.IsFinished && clock.ElapsedMilliseconds - guard < 30_000)
                    await ShootAsync(1);

                await ShootAsync(14);
                await run;
            })));

        Add(list, "cleanup.finished", CleanupArea, "Cleanup run finished, freed space shown", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.FromMilliseconds(30), async viewModel =>
            {
                await viewModel.PrescanAsync();
                await viewModel.RunCleanupAsync();
                await WaitUntilAsync(() => viewModel.IsFinished, 30);
                await Task.Delay(1500);
            })));

        // The same finished run with the drive's free space made up: 6 GB more than before, so the real-gain line and its explanation show.
        Add(list, "cleanup.finished-gain", CleanupArea, "Cleanup run finished, the drive's real free space and the explanation shown", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.FromMilliseconds(30), async viewModel =>
            {
                var freeNow = 84_000_000_000L;
                viewModel.IsLocalFixedReader = _ => true;
                viewModel.FreeBytesReader = _ => freeNow;
                await viewModel.PrescanAsync();
                await viewModel.RunCleanupAsync();
                await WaitUntilAsync(() => viewModel.IsFinished, 30);
                freeNow += 6_000_000_000L;
                viewModel.RefreshDriveFree();
                await Task.Delay(1500);
            })));

        Add(list, "cleanup.stopped", CleanupArea, "Cleanup run stopped half way", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.FromSeconds(4), async viewModel =>
            {
                await viewModel.PrescanAsync();
                var run = viewModel.RunCleanupAsync();
                await WaitUntilAsync(() => viewModel.IsCleaning, 15);
                await Task.Delay(800);
                viewModel.StopCommand.Execute(null);
                await run;
                await Task.Delay(1500);
            })));

        Add(list, "cleanup.history", CleanupArea, "Cleanup history window with several runs", s =>
        {
            var now = DateTimeOffset.Now;
            var viewModel = s.NewCleanupViewModel(seedHistory: history =>
            {
                history.Append(new CleanupHistoryEntry
                {
                    Timestamp = now.AddHours(-2), FreedBytes = 4_800_000_000, SkippedFiles = 3, SkippedBytes = 120_000,
                    Areas =
                    [
                        new CleanupHistoryArea { Id = "user-temp", TitleKey = "CleanupUserTemp", FreedBytes = 1_200_000_000 },
                        new CleanupHistoryArea { Id = "recycle-bin", TitleKey = "CleanupRecycleBin", FreedBytes = 3_600_000_000 },
                    ],
                });
                history.Append(new CleanupHistoryEntry { Timestamp = now.AddDays(-9), FreedBytes = 0, Stopped = true });
            });
            return Task.FromResult(new ReviewScene { Window = new CleanupHistoryWindow(viewModel, expandNewest: true) });
        });

        // The last section with two saved tasks, expanded.
        Add(list, "cleanup.custom-tasks", CleanupArea, "Cleanup window with the custom tasks section and two tasks", s =>
            Task.FromResult(CleanupScene(s, TimeSpan.Zero, async viewModel =>
            {
                await viewModel.PrescanAsync();
                var group = viewModel.Groups.Single(g => g.Key == CleanupGroupKey.CustomTasks);
                group.IsExpanded = true;

                // Scrolls the section into the visible part of the list, like a click on a largest-areas row.
                if (group.Items.FirstOrDefault() is { } first)
                {
                    viewModel.ShowAreaCommand.Execute(first.Target.Id);
                    await Task.Delay(400);
                }
            }, customTasks: s.NewCustomTaskStore())));

        // The editor with a refused folder, a move into one archive and admin rights ticked: every conditional line is showing.
        Add(list, "cleanup.custom-task-editor", CleanupArea, "Task editor with a refused folder, a zip move, the admin rights warning and a test result", s =>
        {
            var editor = new CustomCleanupTaskEditorViewModel(null, s.NewCustomTaskStore(seed: false), s.Logging)
            {
                Name = "Archive scans",
                Folder = @"C:\Windows\System32",
                IsFilterPattern = true,
                NamePatterns = "*.pdf;*.tmp",
                IsActionMove = true,
                Destination = Path.Combine(s.Root, "Archive"),
                Zip = CustomTaskZipMode.OneArchive,
                RunElevated = true,
                TestText = string.Format(LocalizationService.Instance["CustomTaskTestResult"], 12, "48 MB"),
            };
            ReviewPump.Wait(editor.ValidateAsync());
            return Task.FromResult(new ReviewScene { Window = new CustomCleanupTaskWindow(editor) });
        });

        Add(list, "cleanup.large-items", CleanupArea, "What else is big window with a scanned drive: files, a protected row with its lock, long paths", s =>
        {
            var viewModel = new LargeItemsViewModel(s.Logging);
            var longPath = @"D:\Projects\Archive\Customer-Exports\2019\Quarterly-Reports\Raw-Footage-Backup-Final-v2\clip-0001.mov";
            LargeItemRowViewModel Row(string path, long bytes, DateTime changed, bool isProtected, bool isFolder = false) =>
                new(new Services.Cleanup.LargeItems.LargeItem(path, bytes, changed, isProtected), isFolder, viewModel);

            viewModel.Files.Add(Row(longPath, 7L * 1024 * 1024 * 1024, new DateTime(2025, 3, 14), false));
            viewModel.Files.Add(Row(@"C:\hiberfil.sys", 6L * 1024 * 1024 * 1024, new DateTime(2026, 1, 2), true));
            viewModel.Files.Add(Row(@"D:\Games\Setup.iso", 512L * 1024 * 1024, new DateTime(2024, 11, 30), false));
            viewModel.Files.Add(Row(@"D:\Downloads\installer-full.exe", 340L * 1024 * 1024, new DateTime(2026, 5, 9), false));
            viewModel.Folders.Add(Row(@"D:\Projects\Archive", 21L * 1024 * 1024 * 1024, new DateTime(2025, 3, 14), false, isFolder: true));
            viewModel.UnreadableText = string.Format(LocalizationService.Instance["LargeItemsUnreadable"], 2);
            return Task.FromResult(new ReviewScene { Window = new LargeItemsWindow(viewModel) });
        });
    }

    private static ReviewScene CleanupScene(
        ReviewSession session, TimeSpan cleanDelay, Func<CleanupViewModel, Task>? prepare, Action<CleanupHistoryService>? seedHistory = null,
        CustomCleanupTaskStore? customTasks = null)
    {
        var viewModel = session.NewCleanupViewModel(cleanDelay, seedHistory, customTasks);
        var window = new CleanupWindow(viewModel);
        var scene = new ReviewScene { Window = window };
        if (prepare is not null)
            scene.AfterShown = () => prepare(viewModel);

        scene.AddCleanup(() =>
        {
            if (viewModel.IsCleaning)
                viewModel.StopCommand.Execute(null);

            ReviewPump.Wait(WaitUntilAsync(() => !viewModel.IsBusy, 30));
        });
        return scene;
    }
}
#endif

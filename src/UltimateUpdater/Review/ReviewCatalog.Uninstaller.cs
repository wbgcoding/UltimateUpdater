#if DEBUG
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Uninstall;
using UltimateUpdater.ViewModels.Uninstall;
using UltimateUpdater.Views.Uninstall;

namespace UltimateUpdater.Review;

internal static partial class ReviewCatalog
{
    private const string UninstallerArea = "uninstaller";

    private static UninstallListing Listing(
        string name,
        UninstallEntryKind kind = UninstallEntryKind.Program,
        CleanupRiskLevel level = CleanupRiskLevel.Safe,
        UninstallRiskReason reason = UninstallRiskReason.Ordinary,
        long? size = 120_000_000,
        string version = "1.0.0",
        string publisher = "Acme Software",
        bool runnable = true,
        bool selectable = true,
        string? key = null,
        string location = "",
        bool folderEmpty = false,
        bool interactive = false,
        bool isGame = false) =>
        new(
            new InstalledProgramEntry
            {
                Key = key ?? (kind == UninstallEntryKind.StoreApp
                    ? $"appx:{name}"
                    : $@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{name}"),
                InstallLocation = location,
                InstallFolderEmpty = folderEmpty,
                IsGame = isGame,
                Kind = kind,
                Name = name,
                Publisher = publisher,
                Version = version,
                SizeBytes = size,
                InstallDate = new DateOnly(2026, 3, 14),
            },
            runnable
                ? new UninstallPlan { Method = interactive ? UninstallMethod.Interactive : UninstallMethod.QuietString, Executable = @"C:\Program Files\Acme\unins000.exe", Elevated = true }
                : new UninstallPlan { Method = UninstallMethod.Refused, Refusal = UninstallRefusal.NoCommand },
            new UninstallRisk(level, reason, selectable));

    private static IReadOnlyList<UninstallListing> UninstallerInventory() =>
    [
        Listing("7-Zip", size: 5_600_000, version: "24.09", publisher: "Igor Pavlov"),
        Listing("Discord", size: 310_000_000, version: "1.0.9248", publisher: "Discord Inc."),
        Listing("Visual Studio Build Tools 2022 with a very long display name that cannot fit", size: 4_200_000_000, version: "17.10.5", publisher: "Microsoft Corporation", level: CleanupRiskLevel.Considered, reason: UninstallRiskReason.DevRuntime),
        Listing("NVIDIA Graphics Driver 560.94", size: 880_000_000, version: "560.94", publisher: "NVIDIA Corporation", level: CleanupRiskLevel.Risky, reason: UninstallRiskReason.Driver),
        Listing("Old Setup Suite", size: 64_000_000, version: "3.1", publisher: "Contoso", interactive: true),
        Listing("Legacy Tool", size: null, version: "0.9", publisher: string.Empty, runnable: false, level: CleanupRiskLevel.Considered, reason: UninstallRiskReason.Incomplete),
        Listing("Microsoft.WindowsCalculator", UninstallEntryKind.StoreApp, size: 12_000_000, version: "11.2405.1.0", publisher: "Microsoft Corporation"),
        Listing("left-pad", UninstallEntryKind.Package, size: 4_000, version: "1.3.0", publisher: "npm"),
        Listing("Intel Wireless Bluetooth", UninstallEntryKind.Driver, size: 40_000_000, version: "23.40.0.2", publisher: "Intel Corporation", level: CleanupRiskLevel.Risky, reason: UninstallRiskReason.Hardware),
        Listing("KB5039212", UninstallEntryKind.WindowsUpdate, size: null, version: string.Empty, publisher: "Microsoft Corporation"),
    ];

    private static IReadOnlyList<UninstallListing> UninstallerLookalikes() =>
    [
        Listing("Apex Legends", size: 72_000_000_000, key: @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1172470", location: @"D:\Steam\steamapps\common\Apex Legends", publisher: "Respawn", isGame: true),
        Listing("Apex Legends", size: 104_000_000_000, key: @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{D7FBF176-1111-2222-3333-444455556666}", location: @"D:\EA Games\Apex", publisher: "Electronic Arts", isGame: true),
        Listing("skate.", size: 0, key: @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 1222670", location: @"D:\Steam\steamapps\common\skate", folderEmpty: true, publisher: "Electronic Arts", isGame: true),
        Listing("7-Zip", size: 5_600_000, version: "24.09", publisher: "Igor Pavlov"),
    ];

    /// <summary>A full machine: a few hundred programs, for the scroll and the virtualized list.</summary>
    private static IReadOnlyList<UninstallListing> UninstallerManyPrograms() =>
    [
        .. UninstallerInventory(),
        .. Enumerable.Range(1, 300).Select(index => Listing(
            $"Program {index:D3}", size: index * 7_300_000L, version: $"{index % 9}.{index % 7}.{index}", publisher: index % 3 == 0 ? "Contoso" : "Fabrikam",
            runnable: index % 25 != 0, level: index % 11 == 0 ? CleanupRiskLevel.Considered : CleanupRiskLevel.Safe)),
    ];

    /// <summary>The progress window of a run over five programs of the inventory; <paramref name="arrange"/> puts the rows and the uninstaller in the state to show.</summary>
    private static UninstallProgressWindow ProgressWindow(ReviewSession session, Action<UninstallerViewModel, IReadOnlyList<UninstallRowViewModel>> arrange)
    {
        var viewModel = session.NewUninstallerViewModel(UninstallerInventory(), showUnavailable: false);
        string[] names =
        [
            "7-Zip", "Discord", "Old Setup Suite",
            "Visual Studio Build Tools 2022 with a very long display name that cannot fit", "Microsoft.WindowsCalculator",
        ];
        var rows = names.Select(name => viewModel.AllRows.Single(row => row.Name == name)).ToList();
        arrange(viewModel, rows);
        viewModel.Progress = new UninstallProgressViewModel(viewModel, rows);
        return new UninstallProgressWindow(viewModel.Progress);
    }

    private static void Residue(UninstallerViewModel viewModel, int group, UninstallResidueKind kind, string name, string path, bool enabled)
    {
        var target = viewModel.LeftoverGroups[group];
        target.Residue.Add(new UninstallResidueRowViewModel(
            new UninstallResidue(target.Entry, kind, name, path, enabled), (_, _) => { }));
    }

    private static void AddUninstaller(List<ReviewSurface> list)
    {
        Add(list, "uninstaller.progress-preparing", UninstallerArea, "Uninstall progress while the restore point is made: every program waiting, a bar without a figure", s =>
        {
            var window = ProgressWindow(s, (viewModel, rows) =>
            {
                foreach (var row in rows)
                    row.State = UninstallRowState.Waiting;

                viewModel.IsRunning = true;
                viewModel.RestorePointText = viewModel.Loc["InstallRestorePointStep"];
            });
            return Task.FromResult(new ReviewScene { Window = window });
        });

        Add(list, "uninstaller.progress-running", UninstallerArea, "Uninstall progress mid-run: one program removed, one being removed, three waiting, an earlier restore point reused", s =>
        {
            var window = ProgressWindow(s, (viewModel, rows) =>
            {
                rows[0].State = UninstallRowState.Removed;
                rows[1].State = UninstallRowState.Running;
                foreach (var row in rows.Skip(2))
                    row.State = UninstallRowState.Waiting;

                viewModel.IsRunning = true;
                viewModel.RestorePointText = string.Format(viewModel.Loc["UninstallerRestorePointReused"], "14.03.2026 09:12");
            });
            return Task.FromResult(new ReviewScene { Window = window });
        });

        Add(list, "uninstaller.progress-done", UninstallerArea, "Uninstall progress after a run stopped halfway: removed, failed with its reason and Details, restart needed, not started", s =>
        {
            var window = ProgressWindow(s, (_, rows) =>
            {
                rows[0].State = UninstallRowState.Removed;
                rows[1].Reason = "The uninstaller returned an error (code 1603).";
                rows[1].ResultDetail = "Error 1603: A fatal error occurred during installation.\r\nThe feature could not be removed because a file is in use.";
                rows[1].State = UninstallRowState.Failed;
                rows[2].State = UninstallRowState.NeedsRestart;
                rows[3].State = UninstallRowState.NotStarted;
                rows[4].State = UninstallRowState.NotStarted;
            });
            return Task.FromResult(new ReviewScene { Window = window });
        });

        Add(list, "uninstaller.progress-restart", UninstallerArea, "Uninstall progress after a run that needs a restart: the note with the program name, the warning about unsaved work, the buttons Restart now and Later", s =>
        {
            var window = ProgressWindow(s, (viewModel, rows) =>
            {
                viewModel.RestartRequest = _ => Task.CompletedTask;
                rows[0].State = UninstallRowState.Removed;
                rows[1].State = UninstallRowState.Removed;
                rows[2].State = UninstallRowState.NeedsRestart;
                rows[3].State = UninstallRowState.Removed;
                rows[4].State = UninstallRowState.Removed;
            });
            return Task.FromResult(new ReviewScene { Window = window });
        });

        Add(list, "uninstaller.progress-leftovers", UninstallerArea, "Uninstall progress step 2: leftovers per program with a long path, a registry key, a lower-bound size, the total and the select buttons", s =>
        {
            var window = ProgressWindow(s, (viewModel, rows) =>
            {
                rows[0].State = UninstallRowState.Removed;
                rows[1].State = UninstallRowState.Removed;
                viewModel.RunFinished = true;
                viewModel.LeftoversRemoved = 2;
                viewModel.LeftoversFreedBytes = 3L * 1024 * 1024;
                viewModel.LeftoversRestorable = true;
                viewModel.LeftoverGroups.Add(new UninstallLeftoverGroupViewModel(rows[0].Entry,
                [
                    new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Folder, LeftoverLane.User,
                        @"C:\Example\AppData\Roaming\Example\Profiles\a-long-profile-folder-name.default-release\storage\permanent", "profile", true, 48L * 1024 * 1024, true, LeftoverReason.InstallFolder), true, null) { Opener = _ => { } },
                    new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.RegistryKey, LeftoverLane.User,
                        @"HKCU\Software\Example\App", "App", false, 0, Reason: LeftoverReason.PublisherAndNameKey), false, null),
                ]));
                viewModel.LeftoverGroups.Add(new UninstallLeftoverGroupViewModel(rows[1].Entry,
                [
                    new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Shortcut, LeftoverLane.Machine,
                        @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Another Program.lnk", "Another", true, 2048, Reason: LeftoverReason.ShortcutIntoInstallFolder), true, null) { Opener = _ => { } },
                ]));
                viewModel.UpdateLeftoverState();
            });
            return Task.FromResult(new ReviewScene { Window = window });
        });

        Add(list, "uninstaller.progress-residue", UninstallerArea, "Uninstall progress step 2 with Still registered: a service, a task and an autostart entry under one program next to a leftover, one program with only an autostart entry, the Open Autostart window buttons", s =>
        {
            var window = ProgressWindow(s, (viewModel, rows) =>
            {
                rows[0].State = UninstallRowState.Removed;
                rows[1].State = UninstallRowState.Removed;
                viewModel.RunFinished = true;
                viewModel.StartupRequested = (_, _) => { };
                viewModel.LeftoverGroups.Add(new UninstallLeftoverGroupViewModel(rows[0].Entry,
                [
                    new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Folder, LeftoverLane.User,
                        @"C:\Example\AppData\Roaming\Example\Profiles", "profile", true, 48L * 1024 * 1024, true, LeftoverReason.InstallFolder), true, null) { Opener = _ => { } },
                ]));
                viewModel.LeftoverGroups.Add(new UninstallLeftoverGroupViewModel(rows[1].Entry, []));
                Residue(viewModel, 0, UninstallResidueKind.Service, "Example Update Service", @"C:\Program Files\Example\updater\example-update-service-with-a-long-name.exe", true);
                Residue(viewModel, 0, UninstallResidueKind.Task, "Example Update Task", @"C:\Program Files\Example\updater.exe", false);
                Residue(viewModel, 0, UninstallResidueKind.Autostart, "Example", @"C:\Program Files\Example\example.exe", true);
                Residue(viewModel, 1, UninstallResidueKind.Autostart, "Discord", @"C:\Users\Example\AppData\Local\Discord\Update.exe", true);
                viewModel.UpdateLeftoverState();
            });
            return Task.FromResult(new ReviewScene { Window = window });
        });

        Add(list, "uninstaller.progress-search", UninstallerArea, "Uninstall progress as the old program leftover search: found folders, nothing ticked, the headline and the select buttons", s =>
        {
            var window = ProgressWindow(s, (viewModel, rows) =>
            {
                viewModel.IsLeftoverSearch = true;
                var entry = new InstalledProgramEntry { Key = "leftover-search", Name = viewModel.Loc["UninstallerSearchGroup"] };
                viewModel.LeftoverGroups.Add(new UninstallLeftoverGroupViewModel(entry,
                [
                    new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Folder, LeftoverLane.User,
                        @"C:\Example\AppData\Roaming\A-Program-With-A-Rather-Long-Folder-Name\cache\temporary", "A-Program-With-A-Rather-Long-Folder-Name", false, 420L * 1024 * 1024, Reason: LeftoverReason.NameOnly), false, null) { Opener = _ => { } },
                    new UninstallLeftoverItemViewModel(new LeftoverItem(LeftoverKind.Folder, LeftoverLane.User,
                        @"C:\Example\AppData\Local\OldTool", "OldTool", false, 12L * 1024 * 1024, Reason: LeftoverReason.Other), false, null) { Opener = _ => { } },
                ]));
                viewModel.UpdateLeftoverState();
            });
            return Task.FromResult(new ReviewScene { Window = window });
        });

        Add(list, "uninstaller.lookalike", UninstallerArea, "Uninstaller with two same-named games from different launchers and a Steam game with an empty folder", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerLookalikes(), showUnavailable: false);
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.filter-active", UninstallerArea, "Uninstaller filtered by risk and minimum size, with two filters active", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerInventory(), showUnavailable: false);
            viewModel.ApplyFilter(new UninstallFilter
            {
                Risks = new HashSet<CleanupRiskLevel> { CleanupRiskLevel.Safe },
                MinSizeMegabytes = 100,
            });
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.suggestions", UninstallerArea, "Uninstaller with the Suggested filter on: a duplicate install, an entry without files and a large program unused for over a year", s =>
        {
            IReadOnlyList<UninstallListing> listings =
            [
                .. UninstallerLookalikes(),
                Listing("Old Game Collection", size: 38_000_000_000, version: "2.0", publisher: "Contoso Games"),
            ];
            var viewModel = s.NewUninstallerViewModel(
                listings,
                showUnavailable: false,
                (entries, _) => entries.Where(entry => entry.Name == "Old Game Collection").ToDictionary(entry => entry.Key, _ => DateTime.UtcNow.AddDays(-420)));
            viewModel.ApplyFilter(viewModel.Filter with { SuggestedOnly = true });
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.default", UninstallerArea, "Uninstaller as it opens: programs tab, entries that cannot be removed hidden", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerInventory(), showUnavailable: false);
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.hide-games", UninstallerArea, "Uninstaller with games hidden and one filter active", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerLookalikes(), showUnavailable: false, hideGames: true);
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.unavailable", UninstallerArea, "Uninstaller with the filter off: locked rows with their reason", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerInventory(), showUnavailable: true);
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.drivers", UninstallerArea, "Uninstaller on the drivers tab", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerInventory(), showUnavailable: true, tab: UninstallSection.Drivers);
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.many", UninstallerArea, "Uninstaller with three hundred programs, two ticked", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerManyPrograms(), showUnavailable: false);
            foreach (var row in viewModel.ActiveSection.Rows.Where(row => row.Selectable).Skip(3).Take(2))
                row.IsSelected = true;

            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.selected", UninstallerArea, "Uninstaller with rows ticked through the header box, mixed risk", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerInventory(), showUnavailable: false);
            var window = new UninstallerWindow(viewModel);
            var scene = new ReviewScene { Window = window };
            scene.AfterShown = () =>
            {
                viewModel.SelectAllCommand.Execute(null);
                return Task.CompletedTask;
            };
            return Task.FromResult(scene);
        });

        Add(list, "uninstaller.othertab", UninstallerArea, "Uninstaller after a search that matches only on another tab", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerInventory(), showUnavailable: false);
            const string driverQuery = "Bluetooth";
            viewModel.SearchText = driverQuery;
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.nomatch", UninstallerArea, "Uninstaller after a search that matches nothing", s =>
        {
            var viewModel = s.NewUninstallerViewModel(UninstallerInventory(), showUnavailable: false);
            const string noMatchQuery = "no such program";
            viewModel.SearchText = noMatchQuery;
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });

        Add(list, "uninstaller.confirm-few", UninstallerArea, "Uninstall confirmation with three programs, one of them Risky (acknowledge box) and one with its own window", s =>
        {
            var inventory = UninstallerInventory();
            var rows = new[] { "7-Zip", "NVIDIA Graphics Driver 560.94", "Old Setup Suite" }
                .Select(name => new UninstallRowViewModel(inventory.Single(listing => listing.Entry.Name == name)))
                .ToList();
            return Task.FromResult(new ReviewScene { Window = new UninstallConfirmWindow(new UninstallConfirmViewModel(rows, restorePointWanted: true)) });
        });

        Add(list, "uninstaller.confirm-many", UninstallerArea, "Uninstall confirmation with ten programs: six shown, the rest folded behind the expander, sizes partly unknown", s =>
        {
            var rows = UninstallerManyPrograms().Where(listing => listing.Risk.Selectable && listing.Plan.IsRunnable)
                .Take(10)
                .Select(listing => new UninstallRowViewModel(listing))
                .ToList();
            return Task.FromResult(new ReviewScene { Window = new UninstallConfirmWindow(new UninstallConfirmViewModel(rows, restorePointWanted: false)) });
        });

        Add(list, "uninstaller.empty", UninstallerArea, "Uninstaller with nothing installed", s =>
        {
            var viewModel = s.NewUninstallerViewModel([], showUnavailable: false);
            return Task.FromResult(new ReviewScene { Window = new UninstallerWindow(viewModel) });
        });
    }
}
#endif

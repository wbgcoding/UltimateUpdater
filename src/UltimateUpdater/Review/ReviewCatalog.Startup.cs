#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Services.Automation;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;
using UltimateUpdater.Services.Startup;
using UltimateUpdater.ViewModels.Popups;
using UltimateUpdater.ViewModels.Startup;
using UltimateUpdater.Views.Popups;
using UltimateUpdater.Views.Startup;

namespace UltimateUpdater.Review;

internal static partial class ReviewCatalog
{
    private const string StartupArea = "startup";

    /// <summary>A fixed inventory behind the Startup window: nothing is read from the PC, nothing is ever changed.</summary>
    private sealed class ReviewStartupInventory : IStartupInventory
    {
        public IReadOnlyList<StartupEntry> Apps { get; init; } = [];

        public IReadOnlyList<StartupEntry> Services { get; init; } = [];

        public IReadOnlyList<StartupEntry> Tasks { get; init; } = [];

        public Task<IReadOnlyList<StartupEntry>> ReadAppsAsync(CancellationToken cancellationToken) => Task.FromResult(Apps);

        public Task<IReadOnlyList<StartupEntry>> ReadServicesAsync(CancellationToken cancellationToken) => Task.FromResult(Services);

        public Task<IReadOnlyList<StartupEntry>> ReadTasksAsync(CancellationToken cancellationToken) => Task.FromResult(Tasks);

        public Task<(IReadOnlyList<StartupEntry> Entries, int Unreadable)> ReadTasksWithUnreadableAsync(CancellationToken cancellationToken) =>
            Task.FromResult((Tasks, 3));
    }

    /// <summary>An admin helper that is never reached: the review only opens menus and dialogs, it does not run them.</summary>
    private sealed class DeclinedStartupAdminHost : IStartupAdminHost
    {
        public bool WasDeclined => true;

        public Task<bool> RunAsync(string kind, object payload, Func<string, bool> onLine, bool exclusive,
            ElevationSummary? summary, CancellationToken cancellationToken) => Task.FromResult(false);
    }

    private static Task<RegistryBackupService.RegistryBackupResult?> NoStartupBackup(IReadOnlyList<string> roots, CancellationToken token) =>
        Task.FromResult<RegistryBackupService.RegistryBackupResult?>(null);

    private static StartupEntry StartupApp(
        string name, StartupLocation location = StartupLocation.RunUser, StartupImpact impact = StartupImpact.NotMeasured,
        CleanupRiskLevel risk = CleanupRiskLevel.Safe, StartupRiskReason reason = StartupRiskReason.None,
        bool enabled = true, bool system = false, bool locked = false, bool missing = false, string? publisher = "Acme Software") => new()
    {
        Kind = StartupKind.App,
        Location = location,
        Scope = location is StartupLocation.RunMachine or StartupLocation.RunMachine32 or StartupLocation.StartupFolderCommon
            ? StartupScope.Machine
            : StartupScope.User,
        Name = name,
        DisplayName = name,
        Publisher = publisher,
        Enabled = enabled,
        Command = @"C:\Example\" + name + ".exe --background",
        ExecutablePath = @"C:\Example\" + name + ".exe",
        TargetMissing = missing,
        Impact = impact,
        Risk = risk,
        RiskReason = reason,
        IsSystem = system,
        Locked = locked,
    };

    /// <summary>Forty apps that cover every row look: impact in all four steps, red and yellow dots, locked, system, broken, switched off and kept off.</summary>
    private static List<StartupEntry> StartupReviewApps()
    {
        var apps = new List<StartupEntry>
        {
            StartupApp("Discord", impact: StartupImpact.High, publisher: "Discord Inc."),
            StartupApp("Microsoft Teams with a long product name that has to be cut off before it reaches the next column",
                impact: StartupImpact.Medium, publisher: "Microsoft Corporation"),
            StartupApp("Steam", impact: StartupImpact.Low, enabled: false, publisher: "Valve Corporation"),
            StartupApp("Spotify", impact: StartupImpact.Medium, publisher: "Spotify AB"),
            StartupApp("Defender notifier", StartupLocation.RunMachine, risk: CleanupRiskLevel.Risky, reason: StartupRiskReason.Security,
                system: true, publisher: "Microsoft Corporation"),
            StartupApp("Graphics control panel", StartupLocation.RunMachine, risk: CleanupRiskLevel.Risky, reason: StartupRiskReason.DriverHelper,
                publisher: "NVIDIA Corporation"),
            StartupApp("Cloud sync helper", StartupLocation.RunMachine, risk: CleanupRiskLevel.Considered, reason: StartupRiskReason.MachineScope),
            StartupApp("Old updater", risk: CleanupRiskLevel.Considered, reason: StartupRiskReason.BrokenTarget, missing: true, publisher: null),
            StartupApp("Windows Security", StartupLocation.RunMachine, system: true, locked: true, risk: CleanupRiskLevel.Risky,
                reason: StartupRiskReason.SystemCritical, publisher: "Microsoft Corporation"),
            StartupApp("Calculator.lnk", StartupLocation.StartupFolderUser, publisher: null),
            StartupApp("Team dashboard.lnk", StartupLocation.StartupFolderCommon, impact: StartupImpact.None, publisher: null),
            StartupApp("Phone link", StartupLocation.StoreApp, impact: StartupImpact.Low, publisher: "Microsoft Corporation"),
            StartupApp("Windows Terminal", StartupLocation.StoreApp, enabled: false, publisher: "Microsoft Corporation"),
        };

        for (var i = 1; i <= 27; i++)
        {
            apps.Add(StartupApp(
                $"Sample app {i:00}",
                impact: (StartupImpact)(i % 5),
                enabled: i % 4 != 0,
                system: i % 9 == 0,
                risk: i % 7 == 0 ? CleanupRiskLevel.Considered : CleanupRiskLevel.Safe,
                reason: i % 7 == 0 ? StartupRiskReason.Microsoft : StartupRiskReason.None,
                publisher: i % 6 == 0 ? null : "Example Publisher"));
        }

        return apps;
    }

    private static StartupEntry StartupService(string name, StartupServiceStartType type, bool running, bool locked = false, string? publisher = "Microsoft Corporation") => new()
    {
        Kind = StartupKind.Service,
        Location = StartupLocation.Service,
        Scope = StartupScope.Machine,
        Name = name,
        DisplayName = name,
        ServiceName = name,
        Publisher = publisher,
        StartType = type,
        Enabled = type != StartupServiceStartType.Disabled,
        IsRunning = running,
        Locked = locked,
        IsSystem = locked || publisher == "Microsoft Corporation",
        ExecutablePath = @"C:\Example\" + name + ".exe",
        Risk = locked ? CleanupRiskLevel.Risky : CleanupRiskLevel.Safe,
        RiskReason = locked ? StartupRiskReason.SystemCritical : StartupRiskReason.None,
    };

    private static List<StartupEntry> StartupReviewServices() =>
    [
        StartupService("Spooler", StartupServiceStartType.Automatic, running: true),
        StartupService("Fax", StartupServiceStartType.Manual, running: false),
        StartupService("A third party update service with a long display name", StartupServiceStartType.AutomaticDelayed, running: true, publisher: "Some Vendor"),
        StartupService("Vendor sync", StartupServiceStartType.Disabled, running: false, publisher: "Some Vendor"),
        StartupService("RpcSs", StartupServiceStartType.Automatic, running: true, locked: true),
        StartupService("BthServ", StartupServiceStartType.Manual, running: false),
        StartupService("Themes", StartupServiceStartType.Automatic, running: true),
        StartupService("WSearch", StartupServiceStartType.AutomaticDelayed, running: true),
    ];

    private static List<StartupEntry> StartupReviewTasks() =>
    [
        StartupTask("Adobe Acrobat Update Task", StartupTaskTriggers.Time, new DateTime(2026, 12, 9, 8, 30, 0), new DateTime(2026, 12, 10, 8, 30, 0), publisher: "Adobe"),
        StartupTask("OneDrive Standalone Update Task", StartupTaskTriggers.Logon, new DateTime(2026, 12, 8, 7, 0, 0), null),
        StartupTask("Consolidator", StartupTaskTriggers.Boot, null, null, system: true),
        StartupTask("A scheduled task with a long name that is shorter than the window but longer than its column", StartupTaskTriggers.Logon | StartupTaskTriggers.Time,
            new DateTime(2026, 12, 9, 22, 15, 0), new DateTime(2026, 12, 10, 22, 15, 0)),
        StartupTask("Ultimate Updater scan", StartupTaskTriggers.Logon, new DateTime(2026, 12, 10, 7, 55, 0), null, own: true),
    ];

    private static StartupEntry StartupTask(
        string name, StartupTaskTriggers triggers, DateTime? last, DateTime? next, bool system = false, bool own = false, string? publisher = null) => new()
    {
        Kind = StartupKind.Task,
        Location = StartupLocation.Task,
        Scope = StartupScope.Machine,
        Name = name,
        DisplayName = name,
        TaskPath = system ? @"\Microsoft\Windows\Customer Experience Improvement Program\" : @"\",
        Publisher = publisher,
        Enabled = true,
        Triggers = triggers,
        LastRun = last,
        NextRun = next,
        IsSystem = system,
        IsOwn = own,
        Locked = system,
    };

    /// <summary>The window's view model on the fixed inventory, a scratch settings file and a helper that declines everything.</summary>
    private static StartupViewModel NewStartupViewModel(ReviewSession session, StartupTab tab, bool showSystem)
    {
        var settings = session.NewSettings();
        var logging = session.Logging;
        var root = Path.Combine(session.Root, "startup");
        Directory.CreateDirectory(root);

        var apps = StartupReviewApps();
        var inventory = new ReviewStartupInventory { Apps = apps, Services = StartupReviewServices(), Tasks = StartupReviewTasks() };
        var admin = new DeclinedStartupAdminHost();
        var changer = new StartupChanger(logging, new StartupChangerOptions
        {
            Admin = admin, Backup = NoStartupBackup, BackupValues = NoStartupBackup,
            UserRootPath = @"Software\UltimateUpdaterReview\Startup", UserStartupFolder = root,
        });
        var folders = new StartupFolderEditor(logging, new StartupFolderEditorOptions
        {
            UserFolder = root, CommonFolder = root, Admin = admin, Backup = NoStartupBackup,
            UserRootPath = @"Software\UltimateUpdaterReview\Startup", Recycle = _ => false,
        });
        var guard = new StartupGuard(
            logging, new AutomationStateStore(logging, Path.Combine(root, "state.json")),
            _ => apps, (_, _) => StartupChangeOutcome.Done);

        // Two entries a pin keeps off, so the badge and the release item show.
        foreach (var name in new[] { "Discord", "Spotify" })
            StartupGuard.TryPin(settings.Current.StartupManager, apps.First(app => app.Name == name), DateTimeOffset.Now);

        settings.Current.StartupManager.HideSystemEntries = !showSystem;
        var viewModel = new StartupViewModel(inventory, changer, folders, settings, logging, guard)
        {
            Confirm = (_, _, _) => false,
            DependentsReader = _ => [],
            SetClipboardText = _ => { },
            OpenSystemTool = _ => { },
        };

        ReviewPump.Wait(viewModel.OpenAsync());
        viewModel.ActiveSection = viewModel.Sections.Single(section => section.Kind == tab);
        ReviewPump.Wait(viewModel.PendingLoad);
        return viewModel;
    }

    private static ListBoxItem? StartupRowOf(StartupWindow window, string name)
    {
        var list = window.RowList;
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (list.Items[i] is StartupRowViewModel row && row.Name == name
                && list.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem container)
                return container;
        }

        return null;
    }

    /// <summary>A scene that opens one row's right-click menu once the table is laid out.</summary>
    private static Task<ReviewScene> StartupMenuScene(ReviewSession session, StartupTab tab, string rowName)
    {
        var viewModel = NewStartupViewModel(session, tab, showSystem: true);
        var window = new StartupWindow(viewModel);
        var scene = new ReviewScene { Window = window };
        scene.AfterShown = async () =>
        {
            await ReviewPump.SettleAsync();
            var item = StartupRowOf(window, rowName) ?? throw new InvalidOperationException($"The table has no row '{rowName}'.");
            var row = (StartupRowViewModel)item.DataContext;
            var menu = FindFirstGrid(item).ContextMenu;
            window.FillRowMenu(menu, row);
            OpenMenu(scene, "menu", menu, item);
        };
        return Task.FromResult(scene);
    }

    /// <summary>The row template's outer grid, the element that owns the context menu.</summary>
    private static FrameworkElement FindFirstGrid(DependencyObject root)
    {
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (current is Grid { ContextMenu: not null } grid)
                return grid;

            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(current); i++)
                queue.Enqueue(System.Windows.Media.VisualTreeHelper.GetChild(current, i));
        }

        throw new InvalidOperationException("The row has no context menu.");
    }

    private static void AddStartup(List<ReviewSurface> list)
    {
        Add(list, "startup-apps", StartupArea, "Startup window, apps tab: forty entries with impact, risk dots, locked, system, broken, switched off and kept off", s =>
            Task.FromResult(new ReviewScene { Window = new StartupWindow(NewStartupViewModel(s, StartupTab.Apps, showSystem: true)) }));

        Add(list, "startup-apps-hidden", StartupArea, "Startup window, apps tab as it opens: Windows' own entries hidden behind the count", s =>
            Task.FromResult(new ReviewScene { Window = new StartupWindow(NewStartupViewModel(s, StartupTab.Apps, showSystem: false)) }));

        Add(list, "startup-services", StartupArea, "Startup window, services tab: start types, running state, a locked service", s =>
            Task.FromResult(new ReviewScene { Window = new StartupWindow(NewStartupViewModel(s, StartupTab.Services, showSystem: true)) }));

        Add(list, "startup-tasks", StartupArea, "Startup window, tasks tab: triggers, last and next run, the note about unreadable tasks", s =>
            Task.FromResult(new ReviewScene { Window = new StartupWindow(NewStartupViewModel(s, StartupTab.Tasks, showSystem: true)) }));

        Add(list, "startup-menu-app", StartupArea, "Startup window, right-click menu of an app entry that is kept off", s =>
            StartupMenuScene(s, StartupTab.Apps, "Discord"));

        Add(list, "startup-menu-folder", StartupArea, "Startup window, right-click menu of a startup folder shortcut with the edit, rename and delete items", s =>
            StartupMenuScene(s, StartupTab.Apps, "Calculator.lnk"));

        Add(list, "startup-menu-service", StartupArea, "Startup window, right-click menu of a service with the start type submenu", s =>
            StartupMenuScene(s, StartupTab.Services, "Spooler"));

        Add(list, "startup-confirm-service", StartupArea, "Red confirmation before a service gets another start type", s =>
        {
            var loc = LocalizationService.Instance;
            var text = string.Format(System.Globalization.CultureInfo.CurrentCulture, loc["StartupConfirmServiceText"], "Spooler", loc["StartupTypeAutomatic"]);
            return Task.FromResult(new ReviewScene
            {
                Window = new MessageDialogWindow(new MessageDialogViewModel(
                    DialogKind.Warning, loc["AppTitle"], loc["StartupConfirmServiceTitle"], text, loc["StartupConfirmChange"], loc["DialogCancel"],
                    destructive: true)),
            });
        });

        Add(list, "startup-shortcut-dialog", StartupArea, "Add-shortcut dialog of the Startup window with a target that does not exist", s =>
        {
            var model = new StartupShortcutDialogViewModel(StartupShortcutMode.Add, "My tool", @"C:\Missing\folder\tool.exe", "--minimized");
            return Task.FromResult(new ReviewScene { Window = new StartupShortcutDialog(model) });
        });
    }
}
#endif

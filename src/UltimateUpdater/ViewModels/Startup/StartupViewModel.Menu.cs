using System.IO;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.ViewModels.Startup;

// The right-click menus, as lists of commands: the window only turns them into menu items, a test reads them directly.
public sealed partial class StartupViewModel
{
    /// <summary>Asks the window to open the uninstaller for an app entry; unset in a test, which hides the item's action.</summary>
    internal Action<StartupEntry>? UninstallRequested { get; set; }

    internal Action<string> SetClipboardText { get; set; } = System.Windows.Clipboard.SetText;

    /// <summary>Opens a Windows tool by its full path (Services, Task Scheduler); the path is built from the system folder, never from %PATH%.</summary>
    internal Action<string>? OpenSystemTool { get; set; }

    private IReadOnlyList<StartupMenuItem> BuildMenu(StartupRowViewModel row) => row.Kind switch
    {
        StartupKind.Service => ServiceMenu(row),
        StartupKind.Task => TaskMenu(row),
        _ => AppMenu(row),
    };

    /// <summary>An item that changes something: off for a locked row and while another change runs.</summary>
    private StartupMenuItem Change(StartupRowViewModel row, string key, string headerKey, Func<Task> action) =>
        new(key, headerKey, action, isEnabled: !row.IsLocked && !IsBusy);

    /// <summary>An item that only reads or opens something: always on.</summary>
    private static StartupMenuItem Always(string key, string headerKey, Func<Task> action) => new(key, headerKey, action);

    private static Task Done() => Task.CompletedTask;

    private List<StartupMenuItem> AppMenu(StartupRowViewModel row)
    {
        var entry = row.Entry;
        var items = new List<StartupMenuItem>();
        var storeApp = entry.Location == StartupLocation.StoreApp;

        if (storeApp)
        {
            items.Add(Always("open-settings", "StartupOpenWindowsSettings", () =>
            {
                _changer.OpenWindowsSettings();
                return Done();
            }));
        }
        else
        {
            items.Add(row.IsEnabled
                ? Change(row, "disable", "StartupMenuDisable", () => SwitchAsync(row, enabled: false))
                : Change(row, "enable", "StartupMenuEnable", () => SwitchAsync(row, enabled: true)));
        }

        if (StartupGuard.CanPin(entry))
        {
            items.Add(row.IsKeptOff
                ? Change(row, "keep-off-release", "StartupMenuKeepOffRelease", () => ToggleKeepOffAsync(row))
                : Change(row, "keep-off", "StartupMenuKeepOff", () => ToggleKeepOffAsync(row)));
        }

        items.Add(Always("open-folder", "StartupMenuOpenFolder", () =>
        {
            _changer.OpenLocation(entry);
            return Done();
        }));

        if (!storeApp && !entry.TargetMissing)
            items.Add(Change(row, "start", "StartupMenuStart", () => StartNowAsync(row)));

        if (UninstallRequested is { } uninstall)
            items.Add(Change(row, "uninstall", "StartupMenuUninstall", () =>
            {
                uninstall(entry);
                return Done();
            }));

        items.Add(Always("search-web", "StartupMenuSearchWeb", () =>
        {
            _changer.SearchWeb(entry);
            return Done();
        }));

        if (row.CommandText.Length > 0)
            items.Add(Always("copy-command", "StartupMenuCopyCommand", () =>
            {
                CopyCommand(row);
                return Done();
            }));

        if (entry.TargetMissing && entry.Scope == StartupScope.User
            && entry.Location is StartupLocation.RunUser or StartupLocation.RunOnceUser or StartupLocation.StartupFolderUser)
        {
            items.Add(Change(row, "remove-broken", "StartupMenuRemoveBroken", () => RemoveBrokenAsync(row)));
        }

        AddFolderItems(row, items);
        return items;
    }

    private List<StartupMenuItem> ServiceMenu(StartupRowViewModel row)
    {
        var entry = row.Entry;
        var items = new List<StartupMenuItem>
        {
            Change(row, "service-start", "StartupMenuServiceStart", () => ServiceActionAsync(row, ServiceChange.Start)),
            Change(row, "service-stop", "StartupMenuServiceStop", () => ServiceActionAsync(row, ServiceChange.Stop)),
            Change(row, "service-restart", "StartupMenuServiceRestart", () => ServiceActionAsync(row, ServiceChange.Restart)),
        };

        var types = new List<StartupMenuItem>();
        foreach (var type in Enum.GetValues<StartupServiceStartType>())
        {
            var target = type;
            var key = "start-type-" + type.ToString().ToLowerInvariant();
            var item = Change(row, key, StartupRowViewModel.StartTypeKey(type), () => ServiceActionAsync(row, ServiceChange.StartType, target));
            types.Add(new StartupMenuItem(key, StartupRowViewModel.StartTypeKey(type), item.Action, item.IsEnabled)
            {
                IsChecked = entry.StartType == type,
            });
        }

        items.Add(StartupMenuItem.Submenu("start-type", "StartupMenuStartType", types));
        items.Add(Always("open-folder", "StartupMenuOpenFolder", () =>
        {
            _changer.OpenLocation(entry);
            return Done();
        }));
        items.Add(Always("search-web", "StartupMenuSearchWeb", () =>
        {
            _changer.SearchWeb(entry);
            return Done();
        }));
        items.Add(Always("open-services", "StartupMenuOpenServices", () => OpenTool("services.msc")));
        return items;
    }

    private List<StartupMenuItem> TaskMenu(StartupRowViewModel row)
    {
        var entry = row.Entry;
        var items = new List<StartupMenuItem>
        {
            row.IsEnabled
                ? Change(row, "disable", "StartupMenuDisable", () => SwitchAsync(row, enabled: false))
                : Change(row, "enable", "StartupMenuEnable", () => SwitchAsync(row, enabled: true)),
            Change(row, "task-run", "StartupMenuTaskRun", () => RunTaskAsync(row)),
        };

        if (CanDeleteTask(entry))
            items.Add(Change(row, "task-delete", "StartupMenuTaskDelete", () => DeleteTaskAsync(row)));

        items.Add(Always("open-folder", "StartupMenuOpenFolder", () =>
        {
            _changer.OpenLocation(entry);
            return Done();
        }));
        items.Add(Always("search-web", "StartupMenuSearchWeb", () =>
        {
            _changer.SearchWeb(entry);
            return Done();
        }));
        items.Add(Always("open-scheduler", "StartupMenuOpenScheduler", () => OpenTool("taskschd.msc")));
        return items;
    }

    /// <summary>A task the user may delete: neither one of the app's own, nor one below Microsoft's folder, nor a locked one.</summary>
    internal static bool CanDeleteTask(StartupEntry entry) =>
        entry.Kind == StartupKind.Task && entry.TaskPath is { Length: > 0 } path && !entry.IsOwn && !entry.Locked
        && !path.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase);

    private Task OpenTool(string fileName)
    {
        var path = Path.Combine(Environment.SystemDirectory, fileName);
        if (OpenSystemTool is { } open)
            open(path);
        else
            UriLauncher.LaunchDetached(path, _logging);

        return Done();
    }

    private void CopyCommand(StartupRowViewModel row)
    {
        try
        {
            SetClipboardText(row.CommandText);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // another program holds the clipboard; nothing is lost, the user tries again
            _logging.Warn($"Startup window: the clipboard was busy: {ex.GetType().Name}.");
        }
    }

    // Folder entries get their extra items from the shortcut editing part.
    partial void AddFolderItems(StartupRowViewModel row, List<StartupMenuItem> items);
}

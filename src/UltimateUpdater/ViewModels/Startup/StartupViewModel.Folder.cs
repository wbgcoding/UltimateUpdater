using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.ViewModels.Startup;

// The startup folder entries: add (header button), edit, rename and delete (row menu), and the session undo of an edit or a
// rename. Every request goes through StartupFolderEditor, which checks it again, shows the admin prompt for the common
// folder only after its own pre-checks, and moves a deleted entry to the recycle bin.
public sealed partial class StartupViewModel
{
    /// <summary>Shows the shortcut dialog (owned, non-modal) and answers true when the user saved; the window sets it. The default cancels.</summary>
    internal Func<StartupShortcutDialogViewModel, Task<bool>> ShortcutDialog { get; set; } = _ => Task.FromResult(false);

    private bool _shortcutDialogOpen;
    private Func<Task<StartupFolderResult>>? _undo;
    private string _undoName = string.Empty;

    /// <summary>The Add button belongs to the Apps tab, the only one a startup folder shortcut shows in.</summary>
    public bool ShowsAddButton => ActiveSection.Kind == StartupTab.Apps;

    /// <summary>The last edit or rename can be put back; the status line offers it until the next change.</summary>
    public bool HasUndo => _undo is not null;

    partial void AddFolderItems(StartupRowViewModel row, List<StartupMenuItem> items)
    {
        var entry = row.Entry;
        if (entry.Location is not (StartupLocation.StartupFolderUser or StartupLocation.StartupFolderCommon)
            || StartupFolderRules.ExtensionOf(entry.Name) is not { } extension)
        {
            return;
        }

        if (extension == ".lnk")
            items.Add(Change(row, "edit-shortcut", "StartupMenuEditShortcut", () => EditShortcutAsync(row)));

        items.Add(Change(row, "rename", "StartupMenuRename", () => RenameEntryAsync(row)));
        items.Add(Change(row, "delete-entry", "StartupMenuDeleteEntry", () => DeleteEntryAsync(row)));
    }

    private void SetUndo(string name, Func<Task<StartupFolderResult>>? undo)
    {
        _undo = undo;
        _undoName = name;
        OnPropertyChanged(nameof(HasUndo));
    }

    private async Task<bool> AskShortcutAsync(StartupShortcutDialogViewModel dialog)
    {
        if (_shortcutDialogOpen)
            return false;

        _shortcutDialogOpen = true;
        try
        {
            return await ShortcutDialog(dialog);
        }
        finally
        {
            _shortcutDialogOpen = false;
        }
    }

    /// <summary>The header button: a new shortcut in the own startup folder.</summary>
    [RelayCommand]
    internal async Task AddShortcutAsync()
    {
        if (IsBusy)
            return;

        var dialog = new StartupShortcutDialogViewModel(StartupShortcutMode.Add, string.Empty, string.Empty, string.Empty);
        if (!await AskShortcutAsync(dialog))
            return;

        await RunChangeAsync(async () =>
        {
            var result = await Task.Run(() => _folders.AddShortcut(dialog.TargetPath, dialog.ArgumentsOrNull, dialog.BaseName));
            ReportFolderResult(result, dialog.BaseName, targetRefusal: false);
        });
    }

    /// <summary>Edit the program and arguments of a .lnk entry; the name stays.</summary>
    internal async Task EditShortcutAsync(StartupRowViewModel row)
    {
        var entry = row.Entry;
        if (IsBusy || entry.Locked || StartupFolderRules.ExtensionOf(entry.Name) != ".lnk")
            return;

        if (_folders.ReadShortcut(entry) is not { } current)
        {
            ReportFailed(row);
            return;
        }

        var dialog = new StartupShortcutDialogViewModel(
            StartupShortcutMode.Edit, entry.Name[..^".lnk".Length], current.Target, current.Arguments);
        if (!await AskShortcutAsync(dialog))
            return;

        var common = entry.Location == StartupLocation.StartupFolderCommon;
        await RunChangeAsync(async () =>
        {
            var result = await _folders.EditShortcutAsync(entry, dialog.TargetPath, dialog.ArgumentsOrNull, _lifetime.Token);
            ReportFolderResult(result, entry.Name, targetRefusal: common);
            if (result is { Outcome: StartupFolderOutcome.Done, Undo: { } old })
                SetUndo(entry.Name, () => _folders.EditShortcutAsync(entry, old.Target, old.Arguments, _lifetime.Token));
        });
    }

    internal async Task RenameEntryAsync(StartupRowViewModel row)
    {
        var entry = row.Entry;
        if (IsBusy || entry.Locked || StartupFolderRules.ExtensionOf(entry.Name) is not { } known)
            return;

        // The extension keeps the spelling the file has.
        var extension = entry.Name[^known.Length..];
        var dialog = new StartupShortcutDialogViewModel(
            StartupShortcutMode.Rename, entry.Name[..^extension.Length], string.Empty, string.Empty,
            extension, originalFileName: entry.Name);
        if (!await AskShortcutAsync(dialog))
            return;

        var newName = dialog.FileName;
        await RunChangeAsync(async () =>
        {
            var result = await _folders.RenameAsync(entry, newName, _lifetime.Token);
            ReportFolderResult(result, entry.Name, targetRefusal: false);
            if (result.Outcome == StartupFolderOutcome.Done)
            {
                var renamed = entry with { Name = newName, DisplayName = newName };
                SetUndo(newName, () => _folders.RenameAsync(renamed, entry.Name, _lifetime.Token));
            }
        });
    }

    internal async Task DeleteEntryAsync(StartupRowViewModel row)
    {
        var entry = row.Entry;
        if (IsBusy || entry.Locked
            || !Confirm(Loc["StartupConfirmDeleteEntryTitle"], Format("StartupConfirmDeleteEntryText", entry.Name), Loc["StartupConfirmDelete"]))
        {
            return;
        }

        await RunChangeAsync(async () =>
        {
            var result = await _folders.DeleteAsync(entry, _lifetime.Token);
            ReportFolderResult(result, entry.Name, targetRefusal: false);
        });
    }

    /// <summary>Puts back what the last edit or rename changed.</summary>
    [RelayCommand]
    private async Task UndoAsync()
    {
        if (_undo is not { } undo || IsBusy)
            return;

        var name = _undoName;
        await RunChangeAsync(async () =>
        {
            ReportFolderResult(await undo(), name, targetRefusal: false);
        });
    }

    private void ReportFolderResult(StartupFolderResult result, string name, bool targetRefusal)
    {
        switch (result.Outcome)
        {
            case StartupFolderOutcome.Done:
                if (result.MessageKey is { } key && result.Account is { } account)
                    SetStatus(Format(key, account), error: false);

                break;
            case StartupFolderOutcome.Declined:
                SetStatus(Loc["StartupNeedsAdminCancelled"], error: true);
                break;
            case StartupFolderOutcome.Refused when targetRefusal:
                SetStatus(Loc["StartupCommonTargetRefused"], error: true);
                break;
            default:
                SetStatus(Format("StartupChangeFailed", name, Loc["AutostartChangeFailed"]), error: true);
                break;
        }
    }
}

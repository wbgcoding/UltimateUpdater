using UltimateUpdater.Models;
using UltimateUpdater.Services.Platform;
using UltimateUpdater.Services.Startup;
using UltimateUpdater.ViewModels.Startup;

namespace UltimateUpdater.Tests;

/// <summary>What the Startup window offers for startup folder entries (add, edit, rename, delete, undo) and where each change goes.</summary>
public sealed class StartupFolderMenuTests : StartupViewModelFixture
{
    private readonly string _targets = TestTempRun.Create("wu-startup-folder-targets-");

    private string Target(string name = "tool.exe")
    {
        var path = Path.Combine(_targets, name);
        File.WriteAllText(path, "x");
        return path;
    }

    private static StartupEntry FolderEntry(string name, bool common = false) => App(
        name, scope: common ? StartupScope.Machine : StartupScope.User,
        location: common ? StartupLocation.StartupFolderCommon : StartupLocation.StartupFolderUser);

    private async Task<(StartupViewModel Model, StartupRowViewModel Row)> Open(StartupEntry entry)
    {
        _inventory.Apps.Add(entry);
        var model = Model();
        await model.OpenAsync();
        return (model, Row(model, StartupTab.Apps, entry.Name));
    }

    [Fact]
    public async Task A_user_shortcut_offers_edit_rename_and_delete_after_the_common_items()
    {
        var (_, row) = await Open(FolderEntry("Tool.lnk"));

        var keys = Keys(row);

        Assert.Contains("edit-shortcut", keys);
        Assert.Contains("rename", keys);
        Assert.Contains("delete-entry", keys);
        Assert.True(Array.IndexOf(keys, "delete-entry") > Array.IndexOf(keys, "open-folder"));
        Assert.Contains("disable", keys);
    }

    [Fact]
    public async Task An_exe_in_the_folder_offers_rename_and_delete_only()
    {
        var (_, row) = await Open(FolderEntry("Tool.exe"));

        var keys = Keys(row);

        Assert.DoesNotContain("edit-shortcut", keys);
        Assert.Contains("rename", keys);
        Assert.Contains("delete-entry", keys);
    }

    [Fact]
    public async Task A_run_entry_offers_none_of_the_folder_actions()
    {
        var (_, row) = await Open(App("Discord"));

        var keys = Keys(row);

        Assert.DoesNotContain("edit-shortcut", keys);
        Assert.DoesNotContain("rename", keys);
        Assert.DoesNotContain("delete-entry", keys);
    }

    [Fact]
    public async Task A_locked_folder_row_cannot_be_changed()
    {
        var (_, row) = await Open(App("Guard.lnk", locked: true, location: StartupLocation.StartupFolderUser));

        Assert.False(Item(row, "rename").IsEnabled);
        Assert.False(Item(row, "delete-entry").IsEnabled);
    }

    [Fact]
    public async Task Delete_asks_first_and_moves_the_file_to_the_recycle_bin()
    {
        var file = Path.Combine(_folder, "Tool.lnk");
        File.WriteAllText(file, "x");
        var (model, row) = await Open(FolderEntry("Tool.lnk"));
        var asked = new List<string>();
        model.Confirm = (headline, text, primary) =>
        {
            asked.Add(headline + "|" + text + "|" + primary);
            return true;
        };

        await Item(row, "delete-entry").InvokeAsync();

        Assert.Equal([file], _recycled);
        var question = Assert.Single(asked);
        Assert.Contains("Tool.lnk", question);
        Assert.EndsWith("|" + LocalizationService.Instance["StartupConfirmDelete"], question);
    }

    [Fact]
    public async Task A_declined_delete_changes_nothing()
    {
        File.WriteAllText(Path.Combine(_folder, "Tool.lnk"), "x");
        var (model, row) = await Open(FolderEntry("Tool.lnk"));
        model.Confirm = (_, _, _) => false;

        await Item(row, "delete-entry").InvokeAsync();

        Assert.Empty(_recycled);
        Assert.Empty(_admin.Sent);
    }

    [Fact]
    public async Task Delete_of_a_common_folder_entry_goes_to_the_admin_helper_once()
    {
        var (_, row) = await Open(FolderEntry("Shared.lnk", common: true));

        await Item(row, "delete-entry").InvokeAsync();

        var sent = Assert.Single(_admin.Sent);
        Assert.Contains("Shared.lnk", sent);
        Assert.Empty(_recycled);
    }

    [Fact]
    public async Task Rename_of_a_common_folder_entry_goes_to_the_admin_helper_with_the_new_name()
    {
        var (model, row) = await Open(FolderEntry("Shared.lnk", common: true));
        model.ShortcutDialog = dialog =>
        {
            dialog.Name = "Team tool";
            return Task.FromResult(true);
        };

        await Item(row, "rename").InvokeAsync();

        var sent = Assert.Single(_admin.Sent);
        Assert.Contains("Team tool.lnk", sent);
        Assert.True(model.HasUndo);
    }

    [Fact]
    public async Task Rename_of_a_user_entry_moves_the_file_and_the_undo_moves_it_back()
    {
        File.WriteAllText(Path.Combine(_folder, "Old.lnk"), "x");
        var (model, row) = await Open(FolderEntry("Old.lnk"));
        model.ShortcutDialog = dialog =>
        {
            Assert.Equal(StartupShortcutMode.Rename, dialog.Mode);
            Assert.Equal("Old", dialog.Name);
            dialog.Name = "New";
            return Task.FromResult(true);
        };

        await Item(row, "rename").InvokeAsync();

        Assert.True(File.Exists(Path.Combine(_folder, "New.lnk")));
        Assert.False(File.Exists(Path.Combine(_folder, "Old.lnk")));
        Assert.True(model.HasUndo);

        await model.UndoCommand.ExecuteAsync(null);

        Assert.True(File.Exists(Path.Combine(_folder, "Old.lnk")));
        Assert.False(File.Exists(Path.Combine(_folder, "New.lnk")));
        Assert.False(model.HasUndo);
    }

    [Fact]
    public async Task Edit_changes_the_target_and_the_undo_restores_the_old_one()
    {
        var first = Target("first.exe");
        var second = Target("second.exe");
        var link = Path.Combine(_folder, "Tool.lnk");
        StartMenuShortcuts.WriteLink(link, first, "--a", keepExisting: false);
        var (model, row) = await Open(FolderEntry("Tool.lnk"));
        model.ShortcutDialog = dialog =>
        {
            Assert.Equal(StartupShortcutMode.Edit, dialog.Mode);
            Assert.True(dialog.IsNameReadOnly);
            Assert.Equal(first, dialog.Target, ignoreCase: true);
            Assert.Equal("--a", dialog.Arguments);
            dialog.Target = second;
            dialog.Arguments = "--b";
            return Task.FromResult(true);
        };

        await Item(row, "edit-shortcut").InvokeAsync();

        Assert.Equal(second, StartMenuShortcuts.ReadCommand(link)?.Target, ignoreCase: true);
        Assert.Equal("--b", StartMenuShortcuts.ReadCommand(link)?.Arguments);
        Assert.True(model.HasUndo);

        await model.UndoCommand.ExecuteAsync(null);

        Assert.Equal(first, StartMenuShortcuts.ReadCommand(link)?.Target, ignoreCase: true);
        Assert.Equal("--a", StartMenuShortcuts.ReadCommand(link)?.Arguments);
    }

    [Fact]
    public async Task Edit_of_a_common_shortcut_goes_to_the_admin_helper()
    {
        var first = Target("first.exe");
        var second = Target("second.exe");
        StartMenuShortcuts.WriteLink(Path.Combine(_folder, "Shared.lnk"), first, null, keepExisting: false);
        var (model, row) = await Open(FolderEntry("Shared.lnk", common: true));
        model.ShortcutDialog = dialog =>
        {
            dialog.Target = second;
            return Task.FromResult(true);
        };

        await Item(row, "edit-shortcut").InvokeAsync();

        Assert.Single(_admin.Sent);
        Assert.True(model.HasUndo);
    }

    [Fact]
    public async Task A_script_target_for_all_users_is_refused_before_the_prompt()
    {
        var first = Target("first.exe");
        var script = Target("powershell.exe");
        StartMenuShortcuts.WriteLink(Path.Combine(_folder, "Shared.lnk"), first, null, keepExisting: false);
        var (model, row) = await Open(FolderEntry("Shared.lnk", common: true));
        model.ShortcutDialog = dialog =>
        {
            dialog.Target = script;
            return Task.FromResult(true);
        };

        await Item(row, "edit-shortcut").InvokeAsync();

        Assert.Empty(_admin.Sent);
        Assert.Equal(LocalizationService.Instance["StartupCommonTargetRefused"], model.StatusMessage);
        Assert.True(model.IsStatusError);
    }

    [Fact]
    public async Task A_cancelled_prompt_for_the_common_folder_shows_the_cancelled_line()
    {
        _admin.Runs = false;
        _admin.WasDeclined = true;
        var (model, row) = await Open(FolderEntry("Shared.lnk", common: true));

        await Item(row, "delete-entry").InvokeAsync();

        Assert.Equal(LocalizationService.Instance["StartupNeedsAdminCancelled"], model.StatusMessage);
    }

    [Fact]
    public async Task A_dialog_that_was_cancelled_changes_nothing()
    {
        var first = Target("first.exe");
        var link = Path.Combine(_folder, "Tool.lnk");
        StartMenuShortcuts.WriteLink(link, first, null, keepExisting: false);
        var (model, row) = await Open(FolderEntry("Tool.lnk"));

        await Item(row, "edit-shortcut").InvokeAsync();
        await Item(row, "rename").InvokeAsync();

        Assert.Equal(first, StartMenuShortcuts.ReadCommand(link)?.Target, ignoreCase: true);
        Assert.False(model.HasUndo);
        Assert.False(model.HasStatus);
    }

    [Fact]
    public async Task Add_creates_a_shortcut_in_the_own_folder()
    {
        _inventory.Apps.Clear();
        var model = Model();
        await model.OpenAsync();
        var target = Target();
        model.ShortcutDialog = dialog =>
        {
            Assert.Equal(StartupShortcutMode.Add, dialog.Mode);
            dialog.Name = "My tool";
            dialog.Target = target;
            dialog.Arguments = "--quiet";
            return Task.FromResult(true);
        };

        await model.AddShortcutAsync();

        var link = Path.Combine(_folder, "My tool.lnk");
        Assert.Equal(target, StartMenuShortcuts.ReadCommand(link)?.Target, ignoreCase: true);
        Assert.Equal("--quiet", StartMenuShortcuts.ReadCommand(link)?.Arguments);
        Assert.Empty(_admin.Sent);
        Assert.True(model.ShowsAddButton);
    }

    [Fact]
    public async Task The_add_button_belongs_to_the_apps_tab()
    {
        var model = Model();
        model.ActiveSection = model.Sections.Single(section => section.Kind == StartupTab.Services);
        await model.PendingLoad;

        Assert.False(model.ShowsAddButton);
    }

    [Fact]
    public void Add_keeps_save_off_while_the_program_does_not_exist()
    {
        var dialog = new StartupShortcutDialogViewModel(StartupShortcutMode.Add, string.Empty, string.Empty, string.Empty);

        dialog.Name = "Tool";
        Assert.False(dialog.CanSave);
        Assert.False(dialog.TargetMissing);

        dialog.Target = Path.Combine(_targets, "missing.exe");
        Assert.False(dialog.CanSave);
        Assert.True(dialog.TargetMissing);

        dialog.Target = "\"" + Target() + "\"";
        Assert.True(dialog.CanSave);
        Assert.False(dialog.TargetMissing);

        dialog.Name = "bad/name";
        Assert.False(dialog.CanSave);
    }

    [Fact]
    public void Edit_keeps_save_off_for_a_relative_or_network_target()
    {
        var dialog = new StartupShortcutDialogViewModel(StartupShortcutMode.Edit, "Tool", Target(), string.Empty);
        Assert.True(dialog.CanSave);

        dialog.Target = @"\\server\share\tool.exe";
        Assert.False(dialog.CanSave);

        dialog.Target = "tool.exe";
        Assert.False(dialog.CanSave);
    }

    [Fact]
    public void Rename_needs_a_new_valid_name_and_keeps_the_extension()
    {
        var dialog = new StartupShortcutDialogViewModel(
            StartupShortcutMode.Rename, "Tool", string.Empty, string.Empty, ".lnk", originalFileName: "Tool.lnk");

        Assert.False(dialog.CanSave);
        Assert.False(dialog.ShowsTarget);
        Assert.False(dialog.IsDirty);

        dialog.Name = "Tool ";
        Assert.False(dialog.CanSave);

        dialog.Name = "Other tool";
        Assert.True(dialog.CanSave);
        Assert.True(dialog.IsDirty);
        Assert.Equal("Other tool.lnk", dialog.FileName);

        dialog.Name = "a\\b";
        Assert.False(dialog.CanSave);
    }

    [Fact]
    public void Browse_fills_the_target_and_names_a_new_entry_after_the_program()
    {
        var picked = Target("Editor.exe");
        var dialog = new StartupShortcutDialogViewModel(StartupShortcutMode.Add, string.Empty, string.Empty, string.Empty)
        {
            BrowseRequested = () => picked,
        };

        dialog.BrowseCommand.Execute(null);

        Assert.Equal(picked, dialog.Target);
        Assert.Equal("Editor", dialog.Name);
        Assert.True(dialog.CanSave);
    }
}

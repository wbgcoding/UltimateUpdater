using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

/// <summary>The editor of a custom task: what disables Save and why, the live name preview, the round trip into the store and the admin rights switch.</summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public sealed class CustomCleanupTaskEditorViewModelTests
{
    private static string Text(string key) => LocalizationService.Instance[key];

    private static CustomCleanupTaskStore NewStore()
    {
        var logging = new LoggingService();
        var settings = new SettingsService(
            logging, Path.Combine(TestTempRun.Create("wu-custom-editor-"), "settings.json"));
        return new CustomCleanupTaskStore(settings, logging, new AnyFolderPathProbe());
    }

    private static CustomCleanupTaskEditorViewModel NewEditor(
        CustomCleanupTaskStore store, CustomCleanupTask? task = null,
        Func<CustomCleanupTask, CancellationToken, Task<CustomTaskRunResult>>? measure = null) =>
        new(task, store, new AnyFolderPathProbe(), measure, TimeSpan.Zero);

    private static async Task FillValidAsync(CustomCleanupTaskEditorViewModel editor)
    {
        editor.Name = "Old downloads";
        editor.Folder = @"D:\Downloads";
        await editor.ValidateAsync();
    }

    [Fact]
    public async Task A_blocked_folder_disables_Save_and_names_the_reason()
    {
        using var editor = NewEditor(NewStore());
        editor.Name = "Windows tidy";
        editor.Folder = @"C:\Windows\System32";
        await editor.ValidateAsync();

        Assert.False(editor.SaveCommand.CanExecute(null));
        Assert.Equal(Text("CustomTaskPathBlocked"), editor.SourceReason);
    }

    [Fact]
    public async Task A_folder_that_is_not_local_gets_its_own_reason()
    {
        using var editor = NewEditor(NewStore());
        editor.Name = "Share";
        editor.Folder = @"\\server\share\x";
        await editor.ValidateAsync();

        Assert.False(editor.SaveCommand.CanExecute(null));
        Assert.Equal(Text("CustomTaskPathNotLocal"), editor.SourceReason);
    }

    [Fact]
    public async Task A_valid_folder_enables_Save_and_clears_the_reason()
    {
        using var editor = NewEditor(NewStore());
        editor.Name = "Tidy";
        editor.Folder = @"C:\Windows\System32";
        await editor.ValidateAsync();
        Assert.NotNull(editor.SourceReason);

        editor.Folder = @"D:\Downloads";
        await editor.ValidateAsync();

        Assert.Null(editor.SourceReason);
        Assert.True(editor.SaveCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("", @"D:\Downloads", "30")]
    [InlineData("Name", "", "30")]
    [InlineData("Name", @"D:\Downloads", "")]
    [InlineData("Name", @"D:\Downloads", "abc")]
    [InlineData("Name", @"D:\Downloads", "0")]
    [InlineData("Name", @"D:\Downloads", "-3")]
    public async Task Save_stays_off_while_a_needed_field_is_empty_or_not_a_positive_number(string name, string folder, string age)
    {
        using var editor = NewEditor(NewStore());
        editor.Name = name;
        editor.Folder = folder;
        editor.AgeText = age;
        await editor.ValidateAsync();

        Assert.False(editor.SaveCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_move_needs_a_destination_that_is_not_inside_the_source()
    {
        using var editor = NewEditor(NewStore());
        await FillValidAsync(editor);
        editor.IsActionMove = true;
        Assert.False(editor.SaveCommand.CanExecute(null));

        editor.Destination = @"D:\Downloads\Archive";
        await editor.ValidateAsync();

        Assert.Equal(Text("CustomTaskDestinationInsideSource"), editor.DestinationReason);
        Assert.False(editor.SaveCommand.CanExecute(null));

        editor.Destination = @"D:\Archive";
        await editor.ValidateAsync();

        Assert.Null(editor.DestinationReason);
        Assert.True(editor.SaveCommand.CanExecute(null));
    }

    [Fact]
    public void The_preview_follows_the_pattern_and_the_zip_mode()
    {
        using var editor = NewEditor(NewStore());
        editor.Name = "Reports";
        editor.IsActionMove = true;
        editor.Zip = CustomTaskZipMode.OneArchive;

        editor.NamePattern = "{task}-{yyyy}";
        var first = editor.PatternPreview;
        editor.NamePattern = "Backup {task}";
        var second = editor.PatternPreview;

        Assert.Contains("Reports-" + DateTime.Now.Year, first);
        Assert.Contains("Backup Reports", second);
        Assert.NotEqual(first, second);
        Assert.True(editor.Zips);

        editor.Zip = CustomTaskZipMode.None;
        Assert.False(editor.Zips);
    }

    [Fact]
    public async Task Saving_a_new_task_puts_it_in_the_store_and_raises_Saved()
    {
        var store = NewStore();
        using var editor = NewEditor(store);
        var saved = 0;
        editor.Saved += (_, _) => saved++;
        await FillValidAsync(editor);
        editor.IsFilterPattern = true;
        editor.NamePatterns = "*.pdf;*.tmp";
        editor.IsActionDelete = true;
        editor.IncludeSubfolders = false;

        editor.SaveCommand.Execute(null);

        var task = Assert.Single(store.All());
        Assert.Equal(1, saved);
        Assert.Equal("Old downloads", task.Name);
        Assert.Equal(@"D:\Downloads", task.SourceFolder);
        Assert.Equal(CustomTaskFilterKind.NamePattern, task.Filter);
        Assert.Equal("*.pdf;*.tmp", task.NamePatterns);
        Assert.Equal(CustomTaskAction.Delete, task.Action);
        Assert.False(task.IncludeSubfolders);
        Assert.False(task.RunElevated);
    }

    [Fact]
    public async Task A_size_filter_stores_the_bytes_of_the_chosen_unit()
    {
        var store = NewStore();
        using var editor = NewEditor(store);
        await FillValidAsync(editor);
        editor.IsFilterLarger = true;
        editor.SizeText = "2";
        editor.SizeUnit = CustomTaskSizeUnit.GB;

        editor.SaveCommand.Execute(null);

        Assert.Equal(2L * 1024 * 1024 * 1024, Assert.Single(store.All()).SizeBytes);
    }

    [Fact]
    public async Task Editing_keeps_the_identity_and_shows_the_stored_values()
    {
        var store = NewStore();
        var original = new CustomCleanupTask
        {
            Name = "Logs", SourceFolder = @"D:\Logs", Filter = CustomTaskFilterKind.OlderThan,
            AgeValue = 2, AgeUnit = CustomTaskAgeUnit.Hours, Action = CustomTaskAction.Delete,
        };
        Assert.Null(store.Save(original));

        using var editor = NewEditor(store, store.All().Single().Copy());
        Assert.False(editor.IsNew);
        Assert.Equal("Logs", editor.Name);
        Assert.Equal("2", editor.AgeText);
        Assert.Equal(CustomTaskAgeUnit.Hours, editor.AgeUnit);
        Assert.True(editor.IsActionDelete);

        editor.Name = "Logs renamed";
        await editor.ValidateAsync();
        editor.SaveCommand.Execute(null);

        var stored = Assert.Single(store.All());
        Assert.Equal(original.Id, stored.Id);
        Assert.Equal("Logs renamed", stored.Name);
    }

    [Fact]
    public async Task Cancelling_changes_nothing_in_the_store()
    {
        var store = NewStore();
        using (var editor = NewEditor(store))
            await FillValidAsync(editor);

        Assert.Empty(store.All());
    }

    [Fact]
    public async Task Running_with_admin_rights_is_off_by_default_and_ticking_it_disables_the_recycle_bin()
    {
        using var editor = NewEditor(NewStore());
        Assert.False(editor.RunElevated);
        Assert.True(editor.RecycleAvailable);
        Assert.Null(editor.ActionReason);
        Assert.True(editor.IsActionRecycle);

        await FillValidAsync(editor);
        Assert.True(editor.SaveCommand.CanExecute(null));

        editor.RunElevated = true;
        await editor.ValidateAsync();

        Assert.False(editor.RecycleAvailable);
        Assert.Equal(Text("CustomTaskElevatedNoRecycle"), editor.ActionReason);
        Assert.False(editor.SaveCommand.CanExecute(null));

        editor.IsActionDelete = true;
        await editor.ValidateAsync();

        Assert.Null(editor.ActionReason);
        Assert.True(editor.SaveCommand.CanExecute(null));
        Assert.False(string.IsNullOrWhiteSpace(Text("CustomTaskRunElevatedWarning")));
    }

    [Fact]
    public async Task A_task_with_admin_rights_is_saved_with_the_flag()
    {
        var store = NewStore();
        using var editor = NewEditor(store);
        await FillValidAsync(editor);
        editor.IsActionDelete = true;
        editor.RunElevated = true;
        await editor.ValidateAsync();
        editor.SaveCommand.Execute(null);

        Assert.True(Assert.Single(store.All()).RunElevated);
    }

    [Fact]
    public async Task The_test_button_reports_what_the_task_would_do_without_changing_anything()
    {
        CustomCleanupTask? measured = null;
        using var editor = NewEditor(NewStore(), measure: (task, _) =>
        {
            measured = task;
            return Task.FromResult(new CustomTaskRunResult(3, 5L * 1024 * 1024, 0, 0, null));
        });
        await FillValidAsync(editor);

        await editor.TestCommand.ExecuteAsync(null);

        Assert.NotNull(measured);
        Assert.Contains("3", editor.TestText);
        Assert.Contains("5", editor.TestText);
    }

    [Fact]
    public async Task A_refused_test_shows_the_reason_of_the_refusal()
    {
        using var editor = NewEditor(NewStore(), measure: (_, _) =>
            Task.FromResult(new CustomTaskRunResult(0, 0, 0, 0, "CustomTaskPathMissing")));
        await FillValidAsync(editor);

        await editor.TestCommand.ExecuteAsync(null);

        Assert.Equal(Text("CustomTaskPathMissing"), editor.TestText);
    }
}

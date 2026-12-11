using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.Tests;

public partial class CleanupViewModelTests
{
    /// <summary>Hands out what a clean was asked for and reports a fixed result; no file is touched.</summary>
    private sealed class CustomRecordingService(LoggingService logging) : CleanupService(logging)
    {
        public List<string> Cleaned { get; } = [];

        public override Task<CleanupScanResult> ScanAsync(
            CleanupTarget target, CancellationToken cancellationToken, int recycleBinMinAgeDays = 0) =>
            Task.FromResult(new CleanupScanResult(0, 0, 0));

        public override Task<CleanupOutcome> CleanAsync(
            CleanupTarget target, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken,
            PauseGate? pause = null, Models.Settings.RegistryCleanupSettings? registrySettings = null,
            IReadOnlyCollection<string>? selectedLeftoverPaths = null,
            IReadOnlyList<RegistryFinding>? registryFindings = null,
            IReadOnlyCollection<string>? excludedEntryPaths = null,
            bool recycleInsteadOfDelete = false,
            int recycleBinMinAgeDays = 0,
            IReadOnlyCollection<string>? selectedDriverDeviceInstanceIds = null,
            IReadOnlyCollection<string>? selectedDriverPackageNames = null,
            IReadOnlyCollection<string>? selectedPythonVersionPaths = null,
            IReadOnlyCollection<string>? confirmedEntryPaths = null)
        {
            lock (Cleaned)
                Cleaned.Add(target.Id);

            return Task.FromResult(new CleanupOutcome(1024, 1, 0));
        }
    }

    private static CustomCleanupTask NewCustomTask(string name, string folder, bool runElevated = false) => new()
    {
        Name = name,
        SourceFolder = folder,
        Filter = CustomTaskFilterKind.OlderThan,
        AgeValue = 30,
        AgeUnit = CustomTaskAgeUnit.Days,
        Action = CustomTaskAction.Delete,
        RunElevated = runElevated,
    };

    /// <summary>A view model with the custom tasks section, over a store that accepts any folder (the safety rules have their own tests).</summary>
    private static (CleanupViewModel ViewModel, CustomCleanupTaskStore Store, SettingsService Settings, CustomRecordingService Service)
        CreateWithCustomTasks()
    {
        var logging = new LoggingService();
        var settings = CreateSettings();
        var store = new CustomCleanupTaskStore(settings, logging, new AnyFolderPathProbe());
        var service = new CustomRecordingService(logging);
        var viewModel = new CleanupViewModel(service, logging, settings, customTasks: store);
        WpfHarness.WaitForCleanupCatalog(viewModel);
        WpfHarness.DrainViewModelDispatcher();
        return (viewModel, store, settings, service);
    }

    private static List<CleanupItemViewModel> CustomRows(CleanupViewModel viewModel) =>
        viewModel.Groups.Single(g => g.Key == CleanupGroupKey.CustomTasks).Items.ToList();

    [Fact]
    public void Custom_task_rows_follow_the_store()
    {
        var (viewModel, store, _, _) = CreateWithCustomTasks();

        // The section is there without a task, so its "Add task" button can be reached.
        var group = viewModel.Groups.Single(g => g.Key == CleanupGroupKey.CustomTasks);
        Assert.Empty(group.Items);
        Assert.True(group.ShowsEmptyHint);

        var task = NewCustomTask("Old downloads", @"D:\Downloads");
        Assert.Null(store.Save(task));

        var row = Assert.Single(CustomRows(viewModel));
        Assert.Equal("custom:" + task.Id.ToString("D"), row.Target.Id);
        Assert.Equal(CleanupKind.CustomTask, row.Target.Kind);
        Assert.Contains("Old downloads", row.Title);
        Assert.Contains(@"D:\Downloads", row.Description);
        Assert.False(row.IsSelected);
        Assert.Contains(row, viewModel.Items);
        Assert.False(group.ShowsEmptyHint);
        Assert.Equal(CleanupRiskLevel.Considered, row.Target.RiskLevel);

        // A second task joins; the first row stays the same instance.
        Assert.Null(store.Save(NewCustomTask("Screenshots", @"D:\Shots")));
        var rows = CustomRows(viewModel);
        Assert.Equal(2, rows.Count);
        Assert.Same(row, rows[0]);

        // A rename keeps the row and its tick.
        row.IsSelected = true;
        var renamed = store.Find(task.Id)!;
        renamed.Name = "Downloads";
        Assert.Null(store.Save(renamed));
        Assert.Same(row, CustomRows(viewModel)[0]);
        Assert.Contains("Downloads", row.Title);
        Assert.True(row.IsSelected);
    }

    [Fact]
    public void A_changed_task_gets_a_fresh_unticked_row()
    {
        var (viewModel, store, _, _) = CreateWithCustomTasks();
        var task = NewCustomTask("Old downloads", @"D:\Downloads");
        Assert.Null(store.Save(task));
        var before = Assert.Single(CustomRows(viewModel));
        before.IsSelected = true;

        var changed = store.Find(task.Id)!;
        changed.SourceFolder = @"D:\Elsewhere";
        Assert.Null(store.Save(changed));

        var after = Assert.Single(CustomRows(viewModel));
        Assert.NotSame(before, after);
        Assert.False(after.IsSelected);
        Assert.DoesNotContain(before, viewModel.Items);
    }

    [Fact]
    public async Task Custom_task_runs_in_the_file_lane_unelevated()
    {
        Assert.Equal(CleanupViewModel.CleanupLane.File, CleanupViewModel.LaneFor(CleanupKind.CustomTask));

        var (viewModel, store, _, service) = CreateWithCustomTasks();
        var task = NewCustomTask("Old downloads", @"D:\Downloads");
        Assert.Null(store.Save(task));
        var row = Assert.Single(CustomRows(viewModel));
        Assert.False(row.NeedsElevation);

        SelectOnly(viewModel, row);
        viewModel.CreateRestorePointOverride = _ => Task.FromResult(true);
        await viewModel.RunCleanupAsync().WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(["custom:" + task.Id.ToString("D")], service.Cleaned);
        Assert.Equal(1024, row.FreedBytes);
    }

    [Fact]
    public void A_task_with_administrator_rights_is_never_handed_to_the_shared_helper()
    {
        var (viewModel, store, _, _) = CreateWithCustomTasks();
        Assert.Null(store.Save(NewCustomTask("System logs", @"D:\Logs", runElevated: true)));
        var row = Assert.Single(CustomRows(viewModel));

        Assert.True(row.Target.NeedsElevation);
        Assert.False(row.NeedsElevation);
        Assert.False(row.ShowsElevationHint);
        Assert.Throws<InvalidOperationException>(() => CleanupViewModel.ElevatedJobKindFor(CleanupKind.CustomTask));
        Assert.True(row.ShowsCustomNote);
    }

    [Fact]
    public void Deleting_a_task_removes_its_row_and_profile_entries()
    {
        var (viewModel, store, settings, _) = CreateWithCustomTasks();
        var keep = NewCustomTask("Keep", @"D:\Keep");
        var drop = NewCustomTask("Drop", @"D:\Drop");
        Assert.Null(store.Save(keep));
        Assert.Null(store.Save(drop));
        var dropId = "custom:" + drop.Id.ToString("D");
        settings.Current.CleanupProfiles.Add(new CleanupProfile
        {
            Id = "user:" + Guid.NewGuid().ToString("D"),
            Name = "Mine",
            Selection = new Dictionary<string, bool>(StringComparer.Ordinal) { [dropId] = true, ["custom:" + keep.Id.ToString("D")] = true },
        });

        // Nothing is deleted unless the window confirms.
        var dropRow = CustomRows(viewModel).Single(r => r.Target.Id == dropId);
        viewModel.DeleteCustomTaskCommand.Execute(dropRow);
        Assert.Equal(2, CustomRows(viewModel).Count);

        string? asked = null;
        viewModel.ConfirmTaskDeletion = name =>
        {
            asked = name;
            return true;
        };
        viewModel.DeleteCustomTaskCommand.Execute(dropRow);

        Assert.Equal("Drop", asked);
        var left = Assert.Single(CustomRows(viewModel));
        Assert.Equal("custom:" + keep.Id.ToString("D"), left.Target.Id);
        Assert.DoesNotContain(viewModel.Items, i => i.Target.Id == dropId);
        Assert.DoesNotContain(dropId, settings.Current.CleanupProfiles.Single().Selection.Keys);
        Assert.Contains("custom:" + keep.Id.ToString("D"), settings.Current.CleanupProfiles.Single().Selection.Keys);
    }

    [Fact]
    public void Editing_asks_the_window_for_a_copy_of_the_task()
    {
        var (viewModel, store, _, _) = CreateWithCustomTasks();
        var task = NewCustomTask("Old downloads", @"D:\Downloads");
        Assert.Null(store.Save(task));

        var requested = new List<CustomCleanupTask?>();
        viewModel.EditTaskRequested = requested.Add;
        viewModel.AddCustomTaskCommand.Execute(null);
        viewModel.EditCustomTaskCommand.Execute(Assert.Single(CustomRows(viewModel)));

        Assert.Equal(2, requested.Count);
        Assert.Null(requested[0]);
        Assert.Equal(task.Id, requested[1]!.Id);
        Assert.NotSame(requested[1], store.Find(task.Id));
    }

    [Fact]
    public void A_group_checkbox_never_ticks_a_custom_task()
    {
        var (viewModel, store, _, _) = CreateWithCustomTasks();
        Assert.Null(store.Save(NewCustomTask("Old downloads", @"D:\Downloads")));
        var group = viewModel.Groups.Single(g => g.Key == CleanupGroupKey.CustomTasks);

        group.ToggleSelectionCommand.Execute(null);
        viewModel.SelectAllExceptRiskyCommand.Execute(null);

        Assert.All(group.Items, row => Assert.False(row.IsSelected));
    }

    [Fact]
    public void The_confirmation_lists_a_custom_task_with_its_action()
    {
        var (viewModel, store, _, _) = CreateWithCustomTasks();
        Assert.Null(store.Save(NewCustomTask("Old downloads", @"D:\Downloads")));
        var row = Assert.Single(CustomRows(viewModel));
        SelectOnly(viewModel, row);

        var detail = viewModel.BuildConfirmationDetail();

        Assert.Contains("Old downloads", detail);
        Assert.Contains(LocalizationService.Instance["CleanupGroupCustomTasks"], detail);
        Assert.Contains(CustomTaskText.ActionText(row.Target.CustomTask!), detail);
    }

    [Fact]
    public void A_view_model_without_a_store_has_no_custom_section()
    {
        var viewModel = Create(CreateSettings());

        Assert.DoesNotContain(viewModel.Groups, g => g.Key == CleanupGroupKey.CustomTasks);
        Assert.DoesNotContain(viewModel.Items, i => i.Target.Kind == CleanupKind.CustomTask);
    }
}

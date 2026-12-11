using UltimateUpdater.Services.Cleanup.CustomTasks;
namespace UltimateUpdater.Views.Cleanup;

// The custom tasks section's window side: the question before a task is deleted.
public partial class CleanupWindow
{
    /// <summary>Hands the view model the window's questions. A destructive confirmation names the task; the files it works on are never touched by deleting it.</summary>
    private void WireCustomTasks()
    {
        _viewModel.ConfirmTaskDeletion = name =>
        {
            var loc = LocalizationService.Instance;
            return Dialogs.Confirm(
                loc["CustomTaskDelete"],
                string.Format(System.Globalization.CultureInfo.CurrentCulture, loc["CustomTaskDeleteConfirm"], name),
                confirmText: loc["CustomTaskDelete"],
                destructive: true);
        };

        _viewModel.EditTaskRequested = ShowCustomTaskEditor;
    }

    /// <summary>One editor per cleanup window: a second request brings the open one forward. A task arrives as a copy, so Cancel leaves the stored one alone.</summary>
    private void ShowCustomTaskEditor(CustomCleanupTask? task)
    {
        if (_viewModel.CustomTaskStore is not { } store)
            return;

        var existing = OwnedWindows.OfType<CustomCleanupTaskWindow>().FirstOrDefault();
        if (existing is not null)
        {
            existing.Activate();
            return;
        }

        var editor = new CustomCleanupTaskEditorViewModel(task, store, _viewModel.Logging);
        new CustomCleanupTaskWindow(editor) { Owner = this }.Show();
    }
}

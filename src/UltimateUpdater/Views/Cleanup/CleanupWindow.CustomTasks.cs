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
    }
}

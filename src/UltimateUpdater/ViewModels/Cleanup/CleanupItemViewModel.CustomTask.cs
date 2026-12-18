using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Cleanup.CustomTasks;

namespace UltimateUpdater.ViewModels.Cleanup;

// The row of a task the user wrote themselves: its words come from the task, its edit and delete entries sit in the card's menu.
public sealed partial class CleanupItemViewModel
{
    /// <summary>True for a row that stands for one custom task rather than a built-in area.</summary>
    public bool IsCustomTask => Target.Kind == CleanupKind.CustomTask;

    /// <summary>The resource key the last measure refused with (a folder the safety rules no longer allow), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomNoteText), nameof(ShowsCustomNote))]
    private string? customRefusedKey;

    /// <summary>One quiet line under the description: why the task cannot run, or that it runs with administrator rights.</summary>
    public string CustomNoteText => !IsCustomTask
        ? string.Empty
        : CustomRefusedKey is { Length: > 0 } key
            ? LocalizationService.Instance[key]
            : Target.CustomTask is { RunElevated: true }
                ? LocalizationService.Instance["CustomTaskRowAdminNote"]
                : string.Empty;

    public bool ShowsCustomNote => CustomNoteText.Length > 0;

    /// <summary>Opens the editor for this task; set by the window's view model, with this row as parameter.</summary>
    public System.Windows.Input.ICommand? EditCommand { get; internal set; }

    /// <summary>Asks, then removes this task; set by the window's view model, with this row as parameter.</summary>
    public System.Windows.Input.ICommand? DeleteCommand { get; internal set; }

    public string EditHeader => LocalizationService.Instance["CustomTaskEdit"];

    public string DeleteHeader => LocalizationService.Instance["CustomTaskDelete"];

    /// <summary>A rename: the task's behaviour is unchanged, so the row keeps its tick and its figure and only reads its new name.</summary>
    internal void ApplyCustomTarget(CleanupTarget target)
    {
        Target = target;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(DescriptionShort));
        OnPropertyChanged(nameof(CustomNoteText));
        OnPropertyChanged(nameof(ShowsCustomNote));
    }

    private void RefreshCustomTaskText()
    {
        OnPropertyChanged(nameof(CustomNoteText));
        OnPropertyChanged(nameof(EditHeader));
        OnPropertyChanged(nameof(DeleteHeader));
    }
}

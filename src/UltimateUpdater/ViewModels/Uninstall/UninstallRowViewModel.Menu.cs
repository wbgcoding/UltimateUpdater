using System.IO;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Platform;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>The right-click menu of a row: open the folder, copy the name or the uninstall command, search the web, repair or change the program. The text entries run no command; repair and change ask the window first.</summary>
public sealed partial class UninstallRowViewModel
{
    private const string SearchUrlPrefix = "https://duckduckgo.com/?q=";

    /// <summary>Set by the owning window's view model; a row shown without one (the review harness) has a menu that does nothing.</summary>
    internal UninstallRowActions? Actions { get; set; }

    /// <summary>True when the entry names an install folder that exists now as a drive-letter path (a UNC or device path is never opened).</summary>
    public bool HasFolder =>
        FolderPath.Length > 0 && UriLauncher.IsDriveLetterPath(FolderPath) && Path.IsPathFullyQualified(FolderPath)
        && Directory.Exists(FolderPath);

    /// <summary>The command the entry's own uninstaller would run, quiet form first. Shown as text only, never started from here.</summary>
    public string UninstallCommandText =>
        !string.IsNullOrWhiteSpace(Entry.QuietUninstallString) ? Entry.QuietUninstallString.Trim()
        : !string.IsNullOrWhiteSpace(Entry.UninstallString) ? Entry.UninstallString.Trim()
        : string.Empty;

    public bool HasUninstallCommand => UninstallCommandText.Length > 0;

    /// <summary>The web search for the program: its name and publisher, escaped, on an https search page.</summary>
    public string SearchWebUrl => SearchUrlPrefix + Uri.EscapeDataString($"{Name} {Publisher}".Trim());

    public string OpenFolderHeader => LocalizationService.Instance["UninstallerMenuOpenFolder"];

    public string CopyNameHeader => LocalizationService.Instance["UninstallerMenuCopyName"];

    public string CopyCommandHeader => LocalizationService.Instance["UninstallerMenuCopyCommand"];

    public string SearchWebHeader => LocalizationService.Instance["UninstallerMenuSearchWeb"];

    /// <summary>Re-reads what the menu offers when it opens: the folder may have appeared or gone since the row was read.</summary>
    internal void RefreshMenuState()
    {
        OnPropertyChanged(nameof(HasFolder));
        OnPropertyChanged(nameof(HasChangePlan));
        OnPropertyChanged(nameof(HasRepairPlan));
    }

    private void RefreshMenuText()
    {
        OnPropertyChanged(nameof(OpenFolderHeader));
        OnPropertyChanged(nameof(CopyNameHeader));
        OnPropertyChanged(nameof(CopyCommandHeader));
        OnPropertyChanged(nameof(SearchWebHeader));
        OnPropertyChanged(nameof(RepairHeader));
        OnPropertyChanged(nameof(ChangeHeader));
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (HasFolder)
            Actions?.LaunchFolder(FolderPath);
    }

    [RelayCommand]
    private void CopyName() => Actions?.TryCopy(Name);

    [RelayCommand]
    private void CopyUninstallCommand()
    {
        if (HasUninstallCommand)
            Actions?.TryCopy(UninstallCommandText);
    }

    [RelayCommand]
    private void SearchWeb() => Actions?.Launch(SearchWebUrl);
}

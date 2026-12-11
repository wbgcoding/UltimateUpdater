using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Formatting;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.ViewModels.Uninstall;

/// <summary>One leftover of a removed program (a folder, a registry key or a shortcut) with its checkbox.</summary>
public sealed partial class UninstallLeftoverItemViewModel(LeftoverItem item, bool isSelected, Action? selectionChanged) : ObservableObject
{
    public LeftoverItem Item { get; } = item;

    /// <summary>The identity a rescan matches a ticked or unticked item by.</summary>
    internal string Key => $"{Item.Kind}|{Item.Path}";

    public string Path => Item.Path;

    public string SizeText => Item.SizeBytes > 0 ? ByteSize.Format(Item.SizeBytes, Item.IsLowerBound) : string.Empty;

    public string KindText => LocalizationService.Instance[Item.Kind switch
    {
        LeftoverKind.RegistryKey => "UninstallerLeftoverRegistry",
        LeftoverKind.Shortcut => "UninstallerLeftoverShortcut",
        _ => "UninstallerLeftoverFolder",
    }];

    /// <summary>Which rule found the item, as one fixed sentence chosen here from the scanner's reason, never text read from the folder or key.</summary>
    public string ReasonText => LocalizationService.Instance[Item.Reason switch
    {
        LeftoverReason.InstallFolder => "UninstallerLeftoverReasonInstallFolder",
        LeftoverReason.PublisherAndNameFolder => "UninstallerLeftoverReasonPublisherFolder",
        LeftoverReason.PublisherAndNameKey => "UninstallerLeftoverReasonPublisherKey",
        LeftoverReason.ShortcutIntoInstallFolder => "UninstallerLeftoverReasonShortcutInstall",
        LeftoverReason.ShortcutTargetGone => "UninstallerLeftoverReasonShortcutGone",
        LeftoverReason.NameOnly => "UninstallerLeftoverReasonNameOnly",
        _ => "UninstallerLeftoverReasonOther",
    }];

    /// <summary>Why the box starts unticked; null for a certain match, which starts ticked (no tooltip then).</summary>
    public string? WhyUntickedText => Item.Preselected ? null : LocalizationService.Instance["UninstallerLeftoverWhyUnticked"];

    public string OpenInExplorerText => LocalizationService.Instance["UninstallerLeftoverOpenExplorer"];

    /// <summary>The open button shows for a folder and a shortcut; a registry key has no place in Explorer.</summary>
    public bool CanOpenInExplorer => Item.Kind != LeftoverKind.RegistryKey && Opener is not null;

    /// <summary>Opens a folder in Explorer (see <see cref="UninstallRowActions.LaunchFolder"/>, which re-checks that the path is a folder just before it opens it and refuses a file). Set by the window's view model; tests replace it.</summary>
    internal Action<string>? Opener { get; set; }

    /// <summary>
    /// Shows the item in Explorer: the folder itself, or the folder a shortcut sits in. It only opens a window: nothing is
    /// selected, run or removed, and a folder that is gone by now is skipped.
    /// </summary>
    [RelayCommand]
    private void OpenInExplorer()
    {
        if (Opener is not { } open || Item.Kind == LeftoverKind.RegistryKey)
            return;

        var folder = Item.Kind == LeftoverKind.Shortcut ? System.IO.Path.GetDirectoryName(Item.Path) : Item.Path;
        if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder))
            open(folder);
    }

    [ObservableProperty]
    private bool isSelected = isSelected;

    partial void OnIsSelectedChanged(bool value) => selectionChanged?.Invoke();

    public void RefreshText()
    {
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(ReasonText));
        OnPropertyChanged(nameof(WhyUntickedText));
        OnPropertyChanged(nameof(OpenInExplorerText));
    }
}

/// <summary>The leftovers of one removed program, listed under its name.</summary>
public sealed class UninstallLeftoverGroupViewModel : ObservableObject
{
    public UninstallLeftoverGroupViewModel(InstalledProgramEntry entry, IEnumerable<UninstallLeftoverItemViewModel> items)
    {
        Entry = entry;
        Items = [.. items];
        // Residue is filled after the group is shown: the panel bound to HasResidue must hear about it.
        Residue.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasResidue));
    }

    public InstalledProgramEntry Entry { get; }

    public string Name => Entry.Name;

    public ObservableCollection<UninstallLeftoverItemViewModel> Items { get; }

    /// <summary>What of this program still starts at boot or sign-in (display only, no checkboxes); empty for most programs.</summary>
    public ObservableCollection<UninstallResidueRowViewModel> Residue { get; } = [];

    public bool HasResidue => Residue.Count > 0;

    public LocalizationService Loc => LocalizationService.Instance;
}

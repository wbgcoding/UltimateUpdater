using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.ViewModels.Startup;

/// <summary>What the shortcut dialog is for.</summary>
public enum StartupShortcutMode
{
    /// <summary>A new shortcut in the own startup folder: name, program and arguments.</summary>
    Add,

    /// <summary>The program and arguments of an existing shortcut; the name is shown, not editable.</summary>
    Edit,

    /// <summary>One text box: the new name of an entry; its extension stays.</summary>
    Rename,
}

/// <summary>
/// The fields of the shortcut dialog and the rules that keep Save off until the request could pass: a name that follows
/// the startup folder rules and a program that exists. The editor checks everything again before it acts.
/// </summary>
public sealed partial class StartupShortcutDialogViewModel : ObservableObject
{
    private readonly Func<string, bool> _fileExists;
    private readonly string _originalName;
    private readonly string _originalTarget;
    private readonly string _originalArguments;

    internal StartupShortcutDialogViewModel(
        StartupShortcutMode mode, string name, string target, string arguments,
        string extension = "", string originalFileName = "", Func<string, bool>? fileExists = null)
    {
        Mode = mode;
        Extension = extension;
        OriginalFileName = originalFileName;
        _fileExists = fileExists ?? File.Exists;
        _originalName = name;
        _originalTarget = target;
        _originalArguments = arguments;
        this.name = name;
        this.target = target;
        this.arguments = arguments;
    }

    public LocalizationService Loc => LocalizationService.Instance;

    public StartupShortcutMode Mode { get; }

    /// <summary>The extension a rename keeps, shown after the name box (".lnk"); empty otherwise.</summary>
    public string Extension { get; }

    /// <summary>The file name a rename starts from; the rename must differ from it.</summary>
    internal string OriginalFileName { get; }

    public string Title => Loc[Mode switch
    {
        StartupShortcutMode.Add => "StartupShortcutAddTitle",
        StartupShortcutMode.Edit => "StartupShortcutEditTitle",
        _ => "StartupRenameTitle",
    }];

    public bool IsNameReadOnly => Mode == StartupShortcutMode.Edit;

    /// <summary>The program and arguments fields; a rename has only the name.</summary>
    public bool ShowsTarget => Mode != StartupShortcutMode.Rename;

    public bool ShowsExtension => Mode == StartupShortcutMode.Rename && Extension.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(IsDirty))]
    private string name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(IsDirty), nameof(TargetPath), nameof(TargetMissing))]
    private string target;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(IsDirty))]
    private string arguments;

    /// <summary>The program as typed, without blanks and without the quotes a pasted path often carries.</summary>
    public string TargetPath => Target.Trim().Trim('"');

    /// <summary>The name without blanks around it.</summary>
    public string BaseName => Name.Trim();

    /// <summary>The file name a rename asks for.</summary>
    public string FileName => BaseName + Extension;

    /// <summary>The arguments the editor gets: null when the box is empty.</summary>
    public string? ArgumentsOrNull => Arguments.Length == 0 ? null : Arguments;

    private bool TargetUsable => StartupFolderRules.IsValidTargetSpelling(TargetPath) && _fileExists(TargetPath);

    /// <summary>The hint under the program box: something is typed and it is no existing local file.</summary>
    public bool TargetMissing => ShowsTarget && TargetPath.Length > 0 && !TargetUsable;

    public bool CanSave => Mode switch
    {
        StartupShortcutMode.Add => StartupFolderRules.IsValidBaseName(BaseName) && TargetUsable && StartupFolderRules.IsValidArguments(Arguments),
        StartupShortcutMode.Edit => TargetUsable && StartupFolderRules.IsValidArguments(Arguments),
        _ => !string.Equals(FileName, OriginalFileName, StringComparison.OrdinalIgnoreCase)
            && StartupFolderRules.IsValidRename(OriginalFileName, FileName),
    };

    /// <summary>The user typed something: a click beside the dialog must not close it then.</summary>
    public bool IsDirty => !string.Equals(Name, _originalName, StringComparison.Ordinal)
        || !string.Equals(Target, _originalTarget, StringComparison.Ordinal)
        || !string.Equals(Arguments, _originalArguments, StringComparison.Ordinal);

    /// <summary>Opens the file picker and returns the chosen path or null; set by the dialog window.</summary>
    internal Func<string?>? BrowseRequested { get; set; }

    [RelayCommand]
    private void Browse()
    {
        if (BrowseRequested?.Invoke() is not { Length: > 0 } picked)
            return;

        Target = picked;
        // A new entry named after the program it starts, unless the user already typed a name.
        if (Mode == StartupShortcutMode.Add && BaseName.Length == 0)
            Name = Path.GetFileNameWithoutExtension(picked);
    }
}

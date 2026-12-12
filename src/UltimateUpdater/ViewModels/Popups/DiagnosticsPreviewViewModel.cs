using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace UltimateUpdater.ViewModels.Popups;

/// <summary>One tab of the diagnostics preview: the part's translated heading and its exact text.</summary>
public sealed class DiagnosticsPartViewModel(string headerKey, DiagnosticsPart part) : ObservableObject
{
    public string FileName => part.FileName;

    public string Content => part.Content;

    /// <summary>The UIA id of the text box, from the file name ("DiagnosticsText_system").</summary>
    public string AutomationId => "DiagnosticsText_" + Path.GetFileNameWithoutExtension(part.FileName);

    public string Header => LocalizationService.Instance[headerKey];

    /// <summary>What a screen reader announces for the tab item.</summary>
    public override string ToString() => Header;

    internal void Refresh() => OnPropertyChanged(nameof(Header));
}

/// <summary>
/// Backs the diagnostics preview: the four parts shown in full, then one zip written from those same parts to the path
/// the user picks. Nothing is written before the pick and nothing leaves the PC.
/// </summary>
public sealed partial class DiagnosticsPreviewViewModel : ObservableObject, IDisposable
{
    private readonly IReadOnlyList<DiagnosticsPart> _parts;
    private readonly LoggingService _logging;

    public DiagnosticsPreviewViewModel(IReadOnlyList<DiagnosticsPart> parts, LoggingService logging)
    {
        _parts = parts;
        _logging = logging;
        Parts = [.. parts.Select(part => new DiagnosticsPartViewModel(HeaderKey(part.FileName), part))];
        LocalizationService.Instance.PropertyChanged += OnLanguageChanged;
    }

    public LocalizationService Loc => LocalizationService.Instance;

    public ObservableCollection<DiagnosticsPartViewModel> Parts { get; }

    /// <summary>Picks the zip's path: the default file name in, the chosen path (or null) out. The real save dialog by default, replaced in tests.</summary>
    internal Func<string, string?> PathPicker { get; set; } = PickPathWithDialog;

    /// <summary>Opens a folder in Explorer; replaced in tests.</summary>
    internal Action<string>? FolderOpener { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SavedText), nameof(HasSaved))]
    private string? savedPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FailedText), nameof(HasFailed))]
    private string? failureReason;

    /// <summary>True while the file dialog is open: a click in the owner must not close the window under it.</summary>
    internal bool IsSaving { get; private set; }

    public bool HasSaved => SavedPath is not null;

    public bool HasFailed => FailureReason is not null;

    public string SavedText => SavedPath is null ? string.Empty : string.Format(Loc["DiagnosticsSaved"], SavedPath);

    public string FailedText => FailureReason is null ? string.Empty : string.Format(Loc["DiagnosticsSaveFailed"], FailureReason);

    /// <summary>"UltimateUpdater-diagnostics-20261206-1530.zip".</summary>
    internal static string DefaultFileName(DateTime now) =>
        $"UltimateUpdater-diagnostics-{now:yyyyMMdd-HHmm}.zip";

    [RelayCommand]
    private void Save()
    {
        SavedPath = null;
        FailureReason = null;

        string? path;
        IsSaving = true;
        try
        {
            path = PathPicker(DefaultFileName(DateTime.Now));
        }
        finally
        {
            IsSaving = false;
        }

        if (string.IsNullOrEmpty(path))
            return;

        try
        {
            DiagnosticsBundle.WriteZip(_parts, path);
            SavedPath = path;
            _logging.Info("diagnostics package saved by the user");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            FailureReason = ex.Message;
            _logging.Warn($"The diagnostics package could not be saved: {ex.Message}");
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (SavedPath is null || Path.GetDirectoryName(SavedPath) is not { Length: > 0 } folder)
            return;

        if (FolderOpener is { } opener)
            opener(folder);
        else
            UriLauncher.OpenFolderDetached(folder, "diagnostics folder", _logging);
    }

    private static string HeaderKey(string fileName) => fileName switch
    {
        DiagnosticsBundle.SystemFileName => "DiagnosticsPartSystem",
        DiagnosticsBundle.SourcesFileName => "DiagnosticsPartSources",
        DiagnosticsBundle.SettingsFileName => "DiagnosticsPartSettings",
        _ => "DiagnosticsPartLog",
    };

    private static string? PickPathWithDialog(string defaultName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultName,
            DefaultExt = ".zip",
            Filter = "ZIP (*.zip)|*.zip",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(string.Empty);
        foreach (var part in Parts)
            part.Refresh();
    }

    public void Dispose() => LocalizationService.Instance.PropertyChanged -= OnLanguageChanged;
}

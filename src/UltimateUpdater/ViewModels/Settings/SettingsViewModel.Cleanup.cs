using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.ViewModels.Settings;

// The cleanup settings: permanently excluded paths and the registry backup folder.
public partial class SettingsViewModel : ObservableObject
{
    /// <summary>Paths permanently excluded from the cleanup dialog via its right-click menu (<see cref="Models.Settings.AppSettings.CleanupPermanentlyExcludedPaths"/>); this is where one is released again. Rebuilt in place by <see cref="RebuildExcludedPaths"/>, since releasing a path shrinks the list at runtime.</summary>
    public ObservableCollection<ExcludedPathRow> ExcludedPaths { get; } = [];

    public int ExcludedPathCount => ExcludedPaths.Count;

    public bool HasExcludedPaths => ExcludedPaths.Count > 0;

    /// <summary>Drives the empty-state line.</summary>
    public bool HasNoExcludedPaths => ExcludedPaths.Count == 0;

    public string ExcludedPathsHeaderText => string.Format(Loc["SettingsExcludedPathsHeader"], ExcludedPathCount);

    private void RebuildExcludedPaths()
    {
        ExcludedPaths.Clear();
        foreach (var path in _settings.Current.CleanupPermanentlyExcludedPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            ExcludedPaths.Add(new ExcludedPathRow(path, ReleaseExcludedPath));

        OnPropertyChanged(nameof(ExcludedPathCount));
        OnPropertyChanged(nameof(HasExcludedPaths));
        OnPropertyChanged(nameof(HasNoExcludedPaths));
        OnPropertyChanged(nameof(ExcludedPathsHeaderText));
    }

    /// <summary>Case-insensitive, matching <c>CleanupViewModel.PermanentlyExcludePath</c>.</summary>
    private void ReleaseExcludedPath(string path)
    {
        var removed = _settings.Current.CleanupPermanentlyExcludedPaths
            .RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        if (removed == 0)
            return;

        Persist();
        RebuildExcludedPaths();
    }

    /// <summary>Releasing is reversible (cleanup simply offers the path again), so a normal confirm rather than the red one factory reset uses.</summary>
    [RelayCommand]
    private void ReleaseAllExcludedPaths()
    {
        if (ExcludedPaths.Count == 0)
            return;

        if (!Dialogs.Confirm(
                Loc["SettingsExcludedPathReleaseAllConfirmHeadline"],
                Loc["SettingsExcludedPathReleaseAllConfirmBody"],
                confirmText: Loc["SettingsExcludedPathReleaseAll"]))
        {
            return;
        }

        _settings.Current.CleanupPermanentlyExcludedPaths.Clear();
        Persist();
        RebuildExcludedPaths();
    }

    /// <summary>The folder last stored or loaded; what a rejected entry falls back to.</summary>
    private string _acceptedRegistryBackupFolder = string.Empty;

    /// <summary>Set while the box is put back or loaded from settings: neither is user input, so neither is validated.</summary>
    private bool _registryBackupFolderIsProgrammatic;

    partial void OnRegistryBackupFolderChanged(string value)
    {
        if (_registryBackupFolderIsProgrammatic)
            return;

        var problem = RegistryBackupFolderProblem(value);
        if (problem is null)
        {
            _acceptedRegistryBackupFolder = value;
            Apply(s => s.RegistryCleanup.BackupFolder = value);
            return;
        }

        SetRegistryBackupFolderProgrammatically(_acceptedRegistryBackupFolder);
        Dialogs.Warn(Loc["SettingsRegistryBackupFolder"], problem);
    }

    private void SetRegistryBackupFolderProgrammatically(string value)
    {
        _registryBackupFolderIsProgrammatic = true;
        try
        {
            RegistryBackupFolder = value;
        }
        finally
        {
            _registryBackupFolderIsProgrammatic = false;
        }
    }

    /// <summary>Why a typed or picked registry backup folder is refused, or null when fine. The elevated backup only accepts folders inside the user profile, so another folder would silently stop every backup.</summary>
    internal string? RegistryBackupFolderProblem(string folder)
    {
        var rejection = AppPaths.ValidateRegistryBackupFolder(folder);
        return rejection == AppPaths.DataFolderRejection.None ? null : DataFolderRejectionText(rejection);
    }

    /// <summary>The folder picker; the choice goes through the same validation as typed text.</summary>
    [RelayCommand]
    private void BrowseRegistryBackupFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Loc["SettingsRegistryBackupFolder"],
            InitialDirectory = Directory.Exists(RegistryBackupFolder) ? RegistryBackupFolder : AppPaths.DataDirectory,
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            RegistryBackupFolder = dialog.FolderName;
    }
}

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

// The log, report and data folders: opening them and moving the data folder.
public partial class SettingsViewModel : ObservableObject
{
    [RelayCommand]
    private void OpenLogFolder() => UriLauncher.OpenFolderDetached(AppPaths.LogsDirectory, "log folder", _logging);

    /// <summary>Creates the folder first, as <see cref="OpenLogFolder"/> does: it exists only once a report has been saved.</summary>
    [RelayCommand]
    private void OpenReports()
    {
        try
        {
            Directory.CreateDirectory(ErrorReportBuilder.ReportsDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging.Warn($"Could not create the error reports folder: {ex.Message}");
        }

        UriLauncher.LaunchDetached(ErrorReportBuilder.ReportsDirectory, _logging, allowNetworkPath: true);
    }

    /// <summary>The data folder itself; created first like the two above, though in practice it already exists.</summary>
    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging.Warn($"Could not create the data folder: {ex.Message}");
        }

        UriLauncher.LaunchDetached(AppPaths.DataDirectory, _logging, allowNetworkPath: true);
    }

    /// <summary>Picks a new home for the data folder, validates it as the cleanup dialog does, copies everything across and records the location for the next launch. The folder in use is untouched until the restart.</summary>
    [RelayCommand]
    private async Task ChangeDataFolderAsync()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Loc["SettingsDataFolderChange"],
            InitialDirectory = AppPaths.DataDirectory,
        };

        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName))
            return;

        var picked = dialog.FolderName;

        // Only a subfolder this move creates may be removed again if a later step fails. Read before the
        // validation, which creates the subfolder (only its probe file is removed again).
        var createdTarget = !Directory.Exists(AppPaths.EffectiveDataFolderTarget(picked));
        var rejection = AppPaths.ValidateNewDataFolder(picked);
        if (rejection != AppPaths.DataFolderRejection.None)
        {
            Dialogs.Warn(Loc["SettingsDataFolderChange"], DataFolderRejectionText(rejection));
            return;
        }

        // The destination is always the dedicated subfolder, never the picked folder itself.
        var effectiveTarget = AppPaths.EffectiveDataFolderTarget(picked);
        var oldFolder = AppPaths.DataDirectory;

        // The copy can take a while on a slow drive or network share, so it runs off the UI thread; the command stays disabled until done.
        var (moved, blockingSkippedFiles) = await Task.Run(() =>
        {
            var ok = AppPaths.TryMoveDataFolder(effectiveTarget, out var skipped);
            return (ok, skipped);
        });

        if (!moved)
        {
            var message = blockingSkippedFiles.Count > 0
                ? string.Format(Loc["SettingsDataFolderFilesLocked"], FormatSkippedFileNames(blockingSkippedFiles))
                : Loc["SettingsDataFolderCopyFailed"];
            Dialogs.Warn(Loc["SettingsDataFolderChange"], message);
            return;
        }

        // The copy ran while the windows stayed usable: a setting, history entry or report written meanwhile would otherwise be missing from the new folder.
        if (!AppPaths.SyncLiveDataTo(effectiveTarget))
        {
            _logging.Warn("The current history and reports could not be written into the new data folder.");
            AppPaths.DiscardCreatedDataFolder(effectiveTarget, createdTarget);
            Dialogs.Warn(Loc["SettingsDataFolderChange"], Loc["SettingsDataFolderCopyFailed"]);
            return;
        }

        try
        {
            _settings.WriteCopyTo(Path.Combine(effectiveTarget, "settings.json"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging.Warn($"The current settings could not be written into the new data folder: {ex.Message}");
            AppPaths.DiscardCreatedDataFolder(effectiveTarget, createdTarget);
            Dialogs.Warn(Loc["SettingsDataFolderChange"], Loc["SettingsDataFolderCopyFailed"]);
            return;
        }

        if (!AppPaths.WriteDataFolderPointer(effectiveTarget))
        {
            AppPaths.DiscardCreatedDataFolder(effectiveTarget, createdTarget);
            Dialogs.Warn(Loc["SettingsDataFolderChange"], Loc["SettingsDataFolderCopyFailed"]);
            return;
        }

        _logging.Info(
            $"Data folder copied to '{effectiveTarget}'; the previous folder at '{oldFolder}' was left in place.");

        Dialogs.Success(
            Loc["SettingsDataFolderChange"], string.Format(Loc["SettingsDataFolderMoved"], effectiveTarget, oldFolder));
    }

    /// <summary>Up to three file names, then an ellipsis, never the full path.</summary>
    private static string FormatSkippedFileNames(IReadOnlyList<string> files)
    {
        var names = files.Select(Path.GetFileName).Take(3);
        var text = string.Join(", ", names);
        return files.Count > 3 ? text + ", ..." : text;
    }

    private string DataFolderRejectionText(AppPaths.DataFolderRejection reason) => reason switch
    {
        AppPaths.DataFolderRejection.Link => Loc["SettingsDataFolderRejectedLink"],
        AppPaths.DataFolderRejection.SystemFolder => Loc["SettingsDataFolderRejectedSystem"],
        AppPaths.DataFolderRejection.InsideProgramFolder => Loc["SettingsDataFolderRejectedProgram"],
        AppPaths.DataFolderRejection.NonEmptyTarget => Loc["SettingsDataFolderRejectedNonEmpty"],
        AppPaths.DataFolderRejection.InsideCurrentDataFolder => Loc["SettingsDataFolderRejectedCurrent"],
        AppPaths.DataFolderRejection.TempOrCache => Loc["SettingsDataFolderRejectedTempOrCache"],
        AppPaths.DataFolderRejection.OutsideUserProfile => Loc["SettingsRegistryBackupOutsideProfile"],
        _ => Loc["SettingsDataFolderRejectedWritable"],
    };
}

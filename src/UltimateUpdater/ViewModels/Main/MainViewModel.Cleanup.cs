using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Formatting;

namespace UltimateUpdater.ViewModels.Main;

// A quiet dot on the toolbar's cleanup button instead of a banner: it appears when a measured cleanup could free a
// lot safely or the system drive is nearly full, and it goes for the rest of the session once the window was opened.
public partial class MainViewModel
{
    /// <summary>The system drive's root as shown ("C:"), free and total bytes.</summary>
    internal readonly record struct SystemDriveSpace(string Drive, long FreeBytes, long TotalBytes);

    /// <summary>Reads the system drive; a seam so a test never depends on the host disk. Null when it cannot be read.</summary>
    internal Func<SystemDriveSpace?> SystemDriveReader { get; set; } = ReadSystemDrive;

    private CleanupHintKind _cleanupHintKind;
    private long _cleanupHintSelectedBytes;
    private SystemDriveSpace? _cleanupHintDrive;
    private bool _cleanupOpenedThisSession;

    /// <summary>True while the cleanup button carries its dot.</summary>
    [ObservableProperty]
    private bool showsCleanupDot;

    /// <summary>The cleanup button's extra tooltip line, built on every read so a language switch only has to re-raise it. Empty without a dot.</summary>
    public string CleanupHintTooltipText => _cleanupHintKind switch
    {
        CleanupHintKind.LowSpace when _cleanupHintDrive is { } drive => string.Format(
            CultureInfo.CurrentUICulture, Loc["CleanupHintTooltipLowSpace"], drive.Drive, ByteSize.Format(drive.FreeBytes)),
        CleanupHintKind.FreeableSpace => string.Format(
            CultureInfo.CurrentUICulture, Loc["CleanupHintTooltip"], ByteSize.Format(_cleanupHintSelectedBytes)),
        _ => string.Empty,
    };

    /// <summary>
    /// Decides the dot afresh. Called at start-up, when the startup measuring of the cleanup areas finishes and
    /// when the setting changes. Never prompts, never starts a scan; a failing disk read just means no dot.
    /// </summary>
    internal void RefreshCleanupHint()
    {
        var kind = CleanupHintKind.None;
        long selected = 0;
        SystemDriveSpace? drive = null;

        try
        {
            if (!_settings.Current.CleanupHintOff && !_cleanupOpenedThisSession)
            {
                if (_cleanupViewModel is { } measured && HasFinishedMeasuring(measured))
                    selected = measured.SelectedBytes;

                drive = SystemDriveReader();
                kind = CleanupHintRules.Evaluate(selected, drive?.FreeBytes, drive?.TotalBytes);
            }
        }
        catch (Exception ex)
        {
            // A hint is a nicety; it must never stop the window from working.
            _logging.Warn($"Cleanup hint check failed: {ex.Message}");
            kind = CleanupHintKind.None;
        }

        _cleanupHintKind = kind;
        _cleanupHintSelectedBytes = selected;
        _cleanupHintDrive = drive;
        OnPropertyChanged(nameof(CleanupHintTooltipText));
        ShowsCleanupDot = kind != CleanupHintKind.None;
    }

    /// <summary>The cleanup window was opened: the hint did its job and stays quiet for the rest of the session.</summary>
    internal void NoteCleanupOpened()
    {
        _cleanupOpenedThisSession = true;
        RefreshCleanupHint();
    }

    private static bool HasFinishedMeasuring(CleanupViewModel viewModel) =>
        viewModel.HasMeasuredAt && !viewModel.IsScanning && viewModel.Phase == CleanupPhase.Choosing;

    private static SystemDriveSpace? ReadSystemDrive()
    {
        try
        {
            var root = CleanupDriveSpace.SystemRoot();
            var info = new DriveInfo(root);
            return new SystemDriveSpace(root.TrimEnd((char)92, '/'), info.AvailableFreeSpace, info.TotalSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}

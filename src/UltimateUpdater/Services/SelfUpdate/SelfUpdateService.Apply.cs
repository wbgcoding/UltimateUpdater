using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace UltimateUpdater.Services.SelfUpdate;

public sealed partial class SelfUpdateService
{
    /// <summary>True when the running copy sits in a Program Files folder, i.e. it was installed for all
    /// users (the per-user and portable folders are user-writable and live elsewhere).</summary>
    internal static bool IsMachineScopeInstall(string? baseDirectory, IReadOnlyList<string> programFilesRoots)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory))
            return false;

        string dir;
        try
        {
            dir = Path.GetFullPath(baseDirectory);
        }
        catch (Exception)
        {
            return false;
        }

        foreach (var root in programFilesRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;

            var prefix = Path.GetFullPath(root).TrimEnd('\\', '/') + "\\";
            if (dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// How the verified setup is started. For an all-users install it is started elevated right here, while
    /// the verified file is still pinned, so Setup never has to start its own file again by path to get
    /// elevation. A per-user install needs no elevation.
    /// </summary>
    internal static ProcessStartInfo BuildSetupStartInfo(string verifiedPath, bool machineScope, string? setupLogPath = null)
    {
        var info = new ProcessStartInfo { UseShellExecute = true };
        ConfigureSetupStartInfo(info, verifiedPath, machineScope, setupLogPath);
        return info;
    }

    private static void ConfigureSetupStartInfo(
        ProcessStartInfo info, string verifiedPath, bool machineScope, string? setupLogPath)
    {
        info.FileName = verifiedPath;
        // SILENT, not VERYSILENT: Setup shows its own progress window, so the seconds after this app has
        // gone are not a blank screen. FORCECLOSEAPPLICATIONS: without it Setup refuses to replace a
        // running copy and exits with code 5, having done nothing. RELAUNCH=1 starts this app again once
        // Setup is finished: the Restart Manager offers to do that and does not do it
        // reliably, so it is asked for explicitly. FROMAPP tells Setup the app itself started it, which is the
        // only run that may close a busy app without asking.
        info.Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /FORCECLOSEAPPLICATIONS /RELAUNCH=1 /FROMAPP";
        // /LOG: a silent update that fails would otherwise leave no trace at all. The path is built here, never
        // taken from outside, and a path that cannot be quoted safely just means no log. Not for the elevated
        // Setup: it would create and overwrite that file as administrator inside a folder this user owns, where
        // a junction put in its place could redirect the write. It logs to its own default (SetupLogging=yes)
        // in the temp folder of the elevated context.
        if (!machineScope && SetupLog.Argument(setupLogPath) is { } logArgument)
            info.Arguments += " " + logArgument;
        // The elevated Setup runs from a staging folder under %TEMP%, which any process of this user can write
        // to. That is acceptable because the folder is fresh, randomly named and holds only the pinned,
        // signature-verified file, and because Inno Setup 6 protects its Setup against DLL preloading (6.3
        // added further measures on top of the earlier ones), so a file planted next to it is not loaded.
        // Nothing else is trusted to be in that folder.
        if (machineScope)
            info.Verb = "runas";
    }

    /// <summary>Makes room for this Setup's install log and returns its path; null when logging is off, the
    /// Setup runs elevated (<paramref name="machineScope"/>: it logs to its own default) or the folder cannot be
    /// made, which never stops the update. The folder must exist before Setup starts: Setup exits with an error
    /// and no log when the folder of <c>/LOG</c> is missing.</summary>
    internal string? PrepareSetupLog(bool machineScope)
    {
        if (machineScope)
            return null;

        try
        {
            var logs = _setupLogsDirectory();
            if (logs is null)
                return null;

            Directory.CreateDirectory(SetupLog.FolderFor(logs));
            SetupLog.Prune(logs, SetupLog.KeepCount - 1);
            return SetupLog.PathFor(logs, DateTime.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logging.Warn($"Self-update: the install log folder is not available: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Applies a verified artifact. Portable: swap the running exe aside and restart. Installed:
    /// run the verified installer silently, which updates in place and keeps settings.
    /// </summary>
    public SelfUpdateApplyResult Apply(string verifiedPath)
    {
        // Only the artifact THIS service verified and still holds open may be applied. Without these two
        // the method is a "run any file you name" entry point, and the portable digest comparison further
        // down silently passes when there is no digest to compare against.
        if (_verified is null || _verifiedDigest is null)
        {
            _logging.Error("Self-update: refusing to apply an artifact that was not verified in this session.");
            return SelfUpdateApplyResult.Failed;
        }

        if (!string.Equals(
                Path.GetFullPath(verifiedPath), Path.GetFullPath(_verified.Name), StringComparison.OrdinalIgnoreCase))
        {
            _logging.Error("Self-update: refusing to apply a file other than the verified one.");
            return SelfUpdateApplyResult.Failed;
        }

        // The installer keeps running from this file after we return, so only the portable path and
        // every failure path may delete it. What an installed update leaves behind is cleared by
        // SweepStaleDownloads on a later start, once it is old enough that no setup can still use it.
        var artifactStillInUse = false;
        var declined = false;
        var version = _verifiedVersion ?? "?";
        var installed = verifiedPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && _isInstalled();

        try
        {
            if (installed)
            {
                var machineScope = IsMachineScopeInstall(AppContext.BaseDirectory, ProgramFilesPaths.Roots());
                try
                {
                    var setupInfo = new ProcessStartInfo { UseShellExecute = true };
                    ConfigureSetupStartInfo(setupInfo, verifiedPath, machineScope, PrepareSetupLog(machineScope));
                    _startSetup(setupInfo)?.Dispose();
                }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
                {
                    // The user declined the elevation prompt: nothing was started, nothing changes. The
                    // verified file stays pinned so a second click does not download it again.
                    _logging.EventFailed(ActivityLog.SelfUpdate, "apply cancelled: the elevation prompt was declined");
                    declined = true;
                    return SelfUpdateApplyResult.Declined;
                }

                artifactStillInUse = true;
                _logging.Event(ActivityLog.SelfUpdate, ActivityLog.SelfUpdateApplied(version, portable: false));
                return SelfUpdateApplyResult.Started;
            }

            if (ApplyPortable(verifiedPath))
            {
                _logging.Event(ActivityLog.SelfUpdate, ActivityLog.SelfUpdateApplied(version, portable: true));
                return SelfUpdateApplyResult.Started;
            }

            return SelfUpdateApplyResult.Failed;
        }
        catch (Exception ex)
        {
            // Everything, not a list: File.Move and File.Copy also raise NotSupportedException and
            // ArgumentException, and an update that cannot be applied must report a failure, never
            // take the app down.
            _logging.EventFailed(ActivityLog.SelfUpdate, $"apply failed: {ex.Message}");
            return SelfUpdateApplyResult.Failed;
        }
        finally
        {
            if (declined)
            {
                // Nothing started: the pinned, verified file waits for the next click.
            }
            else if (artifactStillInUse)
            {
                // Setup is already running (elevated for an all-users install, so it never starts its own
                // file again by path) and keeps running from this file after we return, so the pin is kept
                // until this process exits and the file is neither released nor deleted here.
                _handedOverSetup?.Dispose();
                _handedOverSetup = _verified;
                _verified = null;
                _verifiedDigest = null;
                _verifiedVersion = null;
            }
            else
            {
                ReleaseVerified();
                TryDeleteStaged(verifiedPath);
            }
        }
    }

    /// <summary>
    /// A running exe cannot be overwritten, but it CAN be renamed, so move it aside, put the new
    /// one in its place, and restart. If the swap fails halfway the old exe is moved back.
    /// </summary>
    private bool ApplyPortable(string verifiedPath) =>
        ApplyPortable(
            verifiedPath, _currentImagePath is null ? Environment.ProcessPath : _currentImagePath(), _verifiedDigest);

    /// <summary>The swap itself, with the image path and the verified digest passed in so a test can run it
    /// against a temp folder.</summary>
    internal bool ApplyPortable(string verifiedPath, string? currentPath, string? verifiedDigest)
    {
        if (currentPath is null)
            return false;

        var backupPath = currentPath + ".old";
        TryDelete(backupPath);

        // ElevationService holds this same file open (FileShare.Read, no delete) for the app's whole
        // lifetime so nobody else can rename it out from under a future elevated job, but that means we
        // cannot rename it either until we let go on purpose.
        var lockedImage = ElevationService.ReleaseSelfImageLock();

        try
        {
            File.Move(currentPath, backupPath);
        }
        catch (Exception ex)
        {
            // Nothing was moved, so the running image is still the original: take the lock back, or the
            // rest of the session runs with nothing stopping a swap before the next elevated launch.
            _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: could not move the running image aside: {ex.Message}");
            ElevationService.RelockSelfImage(_logging, currentPath, lockedImage);
            return false;
        }

        try
        {
            return SwapIn(verifiedPath, currentPath, backupPath, verifiedDigest, lockedImage);
        }
        catch (Exception ex)
        {
            // Whatever failed after the original was moved aside, the original goes back and the lock with it.
            _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: swap failed unexpectedly, rolling back: {ex.Message}");
            try
            {
                RollBack(backupPath, currentPath, _logging, lockedImage);
            }
            catch (Exception rollbackFailure)
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: rollback failed: {rollbackFailure.Message}");
            }

            return false;
        }
    }

    private bool SwapIn(string verifiedPath, string currentPath, string backupPath, string? verifiedDigest, (uint VolumeSerial, ulong FileIndex)? lockedImage)
    {
        // The pin on the DOWNLOAD proves the downloaded bytes are the verified ones, but what gets
        // started is the COPY, and between File.Copy and Process.Start any process running as this user
        // could rewrite it, so the app would launch something no checksum ever covered. The copy
        // is therefore pinned the same way (FileShare.Read: no write, no delete, the loader may still read
        // it) and re-hashed through that very handle before it is started. A mismatch rolls back.
        FileStream? copyPin = null;
        try
        {
            File.Copy(verifiedPath, currentPath, overwrite: true);
            copyPin = new FileStream(currentPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: swap failed, rolled back: {ex.Message}");
            copyPin?.Dispose();
            RollBack(backupPath, currentPath, _logging, lockedImage);
            return false;
        }

        // The handle stays open THROUGH the launch; dropping it before Process.Start would reopen the
        // very window this closes.
        using (copyPin)
        {
            // Blocking is safe here: the only caller, Apply(), always runs inside
            // Task.Run(() => _selfUpdate.Apply(...)) (MainViewModel.SelfUpdate.cs), never on the dispatcher.
            var copyDigest = ComputeSha256Async(copyPin, CancellationToken.None).GetAwaiter().GetResult();
            if (verifiedDigest is not { } expected || !CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(copyDigest), Convert.FromHexString(expected)))
            {
                _logging.EventFailed(ActivityLog.SelfUpdate, "apply: installed copy does not match verified artifact, rolled back");
                copyPin.Dispose();
                RollBack(backupPath, currentPath, _logging, lockedImage);
                return false;
            }

            // Starting the new copy belongs INSIDE the transaction: a new exe that is in place but cannot
            // start must be rolled back, not left with the working old one sitting beside it as a .old
            // file nobody looks at.
            try
            {
                _startSetup(new ProcessStartInfo
                {
                    FileName = currentPath,
                    // The new copy waits for this process before it takes the single-instance lock.
                    Arguments = $"{AfterUpdateHandoff.Argument} {Environment.ProcessId}",
                    UseShellExecute = true,
                })?.Dispose();
            }
            catch (Exception ex)
            {
                // Everything, not a list, same reasoning as the catch in Apply above: Process.Start's
                // failure surface here is unbounded (Win32Exception, missing shell association, and more),
                // and whatever it is, the swap must roll back rather than leave the new exe stuck in place
                // unable to start.
                _logging.EventFailed(ActivityLog.SelfUpdate, $"apply: new copy would not start, rolled back: {ex.Message}");
                copyPin.Dispose();
                RollBack(backupPath, currentPath, _logging, lockedImage);
                return false;
            }
        }

        // The image at this path is now the new copy, which no lock vouches for: until this process exits,
        // an elevated start would launch it by path.
        ElevationService.RefuseElevation(_logging, "a self-update is handing over to the new copy");
        return true;
    }

    /// <summary>
    /// Puts the old image back and re-takes the anti-swap lock that had to be given up for the rename.
    /// Without the second half, a failed update left the app running for the rest of the session with
    /// nothing holding its own exe open, and the elevated worker is started BY PATH, which is exactly what
    /// that lock exists to protect. <see cref="ElevationService.RelockSelfImage"/> fails closed on its own
    /// (elevation is refused for the session if it cannot retake the handle, or the file put back is not
    /// the one <paramref name="lockedImage"/> names), so this needs no second answer for that case.
    /// </summary>
    internal static void RollBack(string backupPath, string currentPath, LoggingService logging, (uint VolumeSerial, ulong FileIndex)? lockedImage)
    {
        try
        {
            TryDelete(currentPath);
            File.Move(backupPath, currentPath);
        }
        catch
        {
            // The old image did not come back, so what sits at the path may be the unverified copy: do not
            // lock it as if it were trusted, refuse elevation for the session instead.
            ElevationService.RefuseElevation(logging, "the previous image could not be restored after a failed update");
            throw;
        }

        ElevationService.RelockSelfImage(logging, currentPath, lockedImage);
    }
}

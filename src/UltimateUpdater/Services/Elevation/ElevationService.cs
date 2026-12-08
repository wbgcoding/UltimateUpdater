using System.Diagnostics;
using System.IO;
using System.Security.Principal;

namespace UltimateUpdater.Services.Elevation;

/// <summary>
/// Least privilege: the main app ALWAYS runs unelevated. Work that needs admin is
/// pushed into a short-lived elevated copy of this same exe (one UAC prompt per batch, not per item).
/// </summary>
public static class ElevationService
{
    /// <summary>
    /// The one elevated mode. Installs, uninstalls and cleanup all run in the same worker so the user is
    /// asked for administrator rights once per session rather than once per action.
    /// </summary>
    public const string WorkerArgument = "--elevated-worker";

    /// <summary>
    /// The argument the Windows service is registered with. It is not a worker mode: only the Service Control Manager
    /// starts it, and <c>ServiceArguments.Decide</c> refuses it in every other combination.
    /// </summary>
    public const string ServiceArgument = "--service";

    /// <summary>Every mode that must stay headless and must not touch the user's data directory.</summary>
    public static readonly string[] WorkerArguments = [WorkerArgument];

    /// <summary>
    /// True only for the dedicated elevated worker process: the signal <see cref="ProcessRunner"/>'s
    /// untrusted-binary gate keys off. Not the same as <see cref="IsElevated"/>, which reflects the OS token
    /// and is also true for the ordinary main process when UAC is off or the account is the built-in
    /// Administrator. Computed once, before <c>OnStartup</c>.
    /// </summary>
    public static readonly bool IsElevatedWorkerProcess = IsWorkerInvocation(Environment.GetCommandLineArgs().Skip(1));

    /// <summary>
    /// True when the first argument (the executable path already removed) is a worker flag. Only the first:
    /// the app starts its worker with the flag leading, and a flag further along is data, for example a path
    /// spelled the same, which must never put a normal start into headless mode.
    /// </summary>
    internal static bool IsWorkerInvocation(IEnumerable<string> argumentsWithoutExecutable) =>
        argumentsWithoutExecutable.FirstOrDefault() is { } first && WorkerArguments.Contains(first, StringComparer.Ordinal);

    public static bool IsElevated
    {
        get
        {
            if (IsElevatedForTest.Value is { } overridden)
                return overridden;

            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Test seam for <see cref="IsElevated"/>, per async flow, so a test proves the unelevated and
    /// elevated paths whatever rights the test runner itself has. Null (the default) reads the real token.</summary>
    internal static readonly AsyncLocal<bool?> IsElevatedForTest = new();

    /// <summary>
    /// Held for the app's lifetime once <see cref="LockSelfImage"/> runs. <see cref="StartWorker"/> resolves
    /// <c>Environment.ProcessPath</c> by name on every launch, and a portable/per-user install sits where the
    /// same user can write, so another process could swap the file and have the next admin job launch it with
    /// admin rights on the back of an approved UAC prompt. <see cref="FileShare.Read"/> (no
    /// <see cref="FileShare.Delete"/>) makes Windows refuse any rename or delete of this file while the handle
    /// is open: prevention, not detection.
    /// </summary>
    private static FileStream? _selfImageLock;

    /// <summary>Taken around every change of <see cref="_selfImageLock"/> and around the whole worker launch,
    /// so a self-update swap cannot begin in the middle of a launch and no launch can begin while the image
    /// is unpinned.</summary>
    private static readonly object SelfImageGate = new();

    /// <summary>
    /// Call once, as early in startup as possible and only in the normal (non-worker) process, before
    /// anything could start an elevated job. Best effort: a machine where the image cannot be opened this
    /// way (unusual filesystem, read-only media) still runs, just without this extra protection.
    /// </summary>
    public static void LockSelfImage(LoggingService logging, string? path = null) =>
        LockSelfImageAt(logging, path ?? Environment.ProcessPath);

    /// <summary>Re-takes the lock after a self-update had to give it up, but only on the very file that was
    /// locked before (<paramref name="released"/>, from <see cref="ReleaseSelfImageLock"/>). While the lock was
    /// off, the image could be renamed away and another file put at its path; locking that one would vouch
    /// for it, so anything else refuses elevation for the session.</summary>
    internal static void RelockSelfImage(LoggingService logging, string path, (uint VolumeSerial, ulong FileIndex)? released)
    {
        if (released is null)
        {
            RefuseElevation(logging, "no lock was held on the running executable before the update, so the file at its path cannot be vouched for");
            return;
        }

        LockSelfImageAt(logging, path, released);
    }

    internal static void LockSelfImageAt(LoggingService logging, string? path, (uint VolumeSerial, ulong FileIndex)? mustBe = null)
    {
        if (path is null)
        {
            RefuseElevation(logging, "the path of the running executable is unknown, so it cannot be locked");
            return;
        }

        try
        {
            var opened = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

            // The worker is started by this very path, so the handle must be the file that path names
            // right now. A junction (or any reparse point) in the folder chain makes the handle land
            // elsewhere, and repointing it later would send the admin launch to a different file.
            if (!HandleIsAtPath(opened, path))
            {
                opened.Dispose();
                RefuseElevation(logging, "the running executable is reached through a link, so the locked file is not the one that would be started");
                return;
            }

            // Checked through the handle that then holds the file, so no swap can slip in after the check.
            if (mustBe is { } expected
                && !(Cleanup.VerifiedDelete.TryGetIdentity(opened.SafeFileHandle, out var identity) && identity == expected))
            {
                opened.Dispose();
                RefuseElevation(logging, "the file at the executable's path is no longer the one that was running");
                return;
            }

            FileStream? previous;
            lock (SelfImageGate)
            {
                previous = _selfImageLock;
                _selfImageLock = opened;
            }

            previous?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fail closed. The lock is what stops anyone renaming this exe aside and putting their own in
            // its place between the UAC prompt and the launch, and the worker is started BY PATH. Without
            // it, elevation is refused for the rest of the session rather than run on trust.
            logging.Error($"Could not lock the running executable against replacement, so elevation stays off: {ex.Message}");
            _elevationRefused = true;
        }
    }

    /// <summary>True when the handle's final path is <paramref name="path"/> itself (casing aside), meaning no
    /// reparse point sits anywhere in the chain. An unreadable final path counts as a mismatch.</summary>
    internal static bool HandleIsAtPath(FileStream handle, string path)
    {
        var actual = Cleanup.RegistryBackupService.TryGetFinalPath(handle.SafeFileHandle);
        if (actual is null)
            return false;

        try
        {
            var expected = Path.GetFullPath(path);
            if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                return true;

            // The same spelling with 8.3 components expanded (a short TEMP path is the usual case).
            return string.Equals(actual, LongPathOf(expected), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string LongPathOf(string path)
    {
        var buffer = new System.Text.StringBuilder(512);
        var length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
        if (length > buffer.Capacity)
        {
            buffer.Capacity = (int)length + 1;
            length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
        }

        return length == 0 ? path : buffer.ToString();
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string shortPath, System.Text.StringBuilder longPath, uint bufferLength);

    /// <summary>
    /// True once <see cref="LockSelfImage"/> has failed or <see cref="RefuseElevation"/> was called: no
    /// elevated worker may be started for the rest of this process's life. Production code never resets it
    /// (releasing the image lock does not), only the test seam below does.
    /// </summary>
    private static bool _elevationRefused;

    /// <summary>Whether elevation is switched off for this process; test-visible because there is no other
    /// getter.</summary>
    internal static bool IsElevationRefused => _elevationRefused;

    /// <summary>Switches elevation off for the rest of the session, for a state in which the image the
    /// worker would be started from can no longer be vouched for.</summary>
    internal static void RefuseElevation(LoggingService logging, string reason)
    {
        logging.Error($"Elevation stays off for this session: {reason}.");
        _elevationRefused = true;
    }

    /// <summary>Why a worker may not be launched right now, or null when it may: elevation was refused, or the
    /// running image is not pinned (a portable self-update swap has it unlocked, so the path could name a
    /// missing or half-replaced file).</summary>
    internal static string? WorkerRefusalReason()
    {
        if (_elevationRefused)
            return "this copy could not be locked against replacement";

        return _selfImageLock is null
            ? "the running executable is not locked against replacement right now (an update is replacing it)"
            : null;
    }

    /// <summary>Test seam: static state would otherwise leak between tests.</summary>
    internal static void ResetElevationRefusalForTests() => _elevationRefused = false;

    /// <summary>
    /// Releases the lock above. <see cref="SelfUpdateService"/>'s portable path renames this same file on
    /// purpose (moves the running exe aside, copies the verified update into its place) and must call this
    /// first, or the rename fails with the sharing violation the lock exists to cause. Safe to call if the
    /// lock was never taken. Returns the identity of the file that was locked (null when none was held or it
    /// cannot be read), for <see cref="RelockSelfImage"/>.
    /// </summary>
    public static (uint VolumeSerial, ulong FileIndex)? ReleaseSelfImageLock()
    {
        // Waits for a launch that is already under way: the swap must not pull the image out from under it.
        (uint VolumeSerial, ulong FileIndex)? released = null;
        FileStream? previous;
        lock (SelfImageGate)
        {
            previous = _selfImageLock;
            _selfImageLock = null;
        }

        if (previous is not null && Cleanup.VerifiedDelete.TryGetIdentity(previous.SafeFileHandle, out var identity))
            released = identity;

        previous?.Dispose();
        return released;
    }

    /// <summary>
    /// Starts the elevated worker. Returns null if the user declined the UAC prompt: a declined
    /// prompt is a normal outcome, not an error to throw on.
    /// The worker is told nothing but the pipe to call back on and which process is serving it. What
    /// it should install arrives over that pipe, so there is no job file on disk for another process
    /// running as this user to swap out between being written and being read by the elevated copy.
    /// The process id is not a secret and does not need to be: it lets the worker refuse a pipe served
    /// by anyone other than the app that started it, and no other process can own that id.
    /// </summary>
    public static Process? StartWorker(string pipeName, LoggingService logging) =>
        StartWorker(WorkerArgument, pipeName, logging);

    /// <summary>
    /// Set true only by the test assembly's module initializer. It makes a real UAC prompt on a developer's
    /// machine impossible if a test reaches this far despite every other seam.
    /// </summary>
    internal static bool BlockRealLaunchForTests { get; set; }

    /// <inheritdoc cref="StartWorker(string, LoggingService)"/>
    public static Process? StartWorker(string workerArgument, string pipeName, LoggingService logging)
    {
        if (BlockRealLaunchForTests)
            throw new InvalidOperationException(
                "Refusing to start a real elevated worker from the test process.");

        // The elevated copy must not come up with a profiler, a standalone GC or a startup hook named by the
        // user's environment: the runtime would load it into the administrator process before any of our code
        // runs. Dropped from this process first, so nothing is handed on.
        var scrubbed = NativeLoadEnvironment.Scrub();
        if (scrubbed.Count > 0)
            logging.Warn($"Removed runtime load variables from the environment before starting the elevated worker: {string.Join(", ", scrubbed)}");

        // Scrubbing this process is not enough: the runas child gets a fresh block built from the machine key
        // plus the user's own HKCU\Environment, which the unelevated user can write. A planted profiler or
        // startup hook there would load into the administrator process before the worker can refuse it. The
        // block is built only after the consent prompt, so this look cannot see a value written while the
        // prompt is open (accepted residual, see INVARIANTS); the worker's own check then refuses with exit code 6.
        var planted = NativeLoadEnvironment.FindSetInUserRegistry();
        if (planted.Count > 0)
        {
            logging.Error("Refusing to start the elevated worker: the user environment in the registry sets "
                + $"{string.Join(", ", planted)}. Remove it and try again.");
            return null;
        }

        if (Environment.ProcessPath is not { } selfPath)
        {
            RefuseElevation(logging, "the path of the running executable is unknown");
            return null;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = selfPath,
            UseShellExecute = true, // required for the runas verb
            Verb = "runas",
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        startInfo.ArgumentList.Add(workerArgument);
        startInfo.ArgumentList.Add(pipeName);
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString());

        // The check and the launch share one gate with the lock swap, so the image cannot be released
        // between them. A self-update swap waits here for the UAC prompt to be answered.
        lock (SelfImageGate)
        {
            if (WorkerRefusalReason() is { } why)
            {
                logging.Error($"Refusing to start the elevated worker: {why}.");
                return null;
            }

            try
            {
                return Process.Start(startInfo);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                // 1223 = ERROR_CANCELLED, the user dismissed the UAC prompt
                if (ex.NativeErrorCode == 1223)
                {
                    logging.Info("Elevation declined by user.");
                    return null;
                }

                logging.Error("Failed to start elevated worker", ex);
                throw;
            }
        }
    }
}

using System.IO;
using System.Security.Principal;

namespace UltimateUpdater.Services.Cli;

/// <summary>
/// Tells a window start that the single-instance lock is held by a command line run and not by a window: a second
/// named mutex, held for the life of the run. Only a hint for the message the window start shows; the lock itself is
/// the single-instance mutex, which the command line takes like the window does.
/// </summary>
internal static class CliRunMarker
{
    private static Mutex? _held;

    private static string Name()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return SingleInstanceService.BuildMutexName(identity.User?.Value ?? "unknown") + "-cli";
    }

    /// <summary>Marks this process as a command line run until it ends or <see cref="Release"/> is called.</summary>
    public static void Hold()
    {
        try
        {
            _held ??= new Mutex(initiallyOwned: false, Name());
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            // Only the hint is lost; the lock itself is the single-instance mutex.
        }
    }

    public static void Release()
    {
        _held?.Dispose();
        _held = null;
    }

    /// <summary>True while a command line run of this user holds the marker.</summary>
    public static bool IsActive()
    {
        try
        {
            if (!Mutex.TryOpenExisting(Name(), out var other))
                return false;

            other.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            return false;
        }
    }
}

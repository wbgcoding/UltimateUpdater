using System.Runtime.InteropServices;

namespace UltimateUpdater.Services.Automation;

/// <summary>
/// Whether the user is busy in a way that automatic runs and messages should wait for: a full-screen game, a
/// presentation or "do not disturb" (Focus). The answer comes from the shell, which also covers a full-screen
/// video player; a failed query reads as "not busy" so nothing is held back for ever.
/// </summary>
internal static class QuietMode
{
    private const int Busy = 2;
    private const int RunningD3dFullScreen = 3;
    private const int PresentationMode = 4;
    private const int QuietTime = 6;

    private static readonly AsyncLocal<Func<bool>?> Override = new();

    /// <summary>Test seam: replaces the shell query. Async-local, so a test's override never leaks into a test running beside it.</summary>
    internal static Func<bool>? OverrideForTest
    {
        get => Override.Value;
        set => Override.Value = value;
    }

    public static bool IsUserBusy()
    {
        if (OverrideForTest is { } overridden)
            return overridden();

        try
        {
            return SHQueryUserNotificationState(out var state) == 0
                && state is Busy or RunningD3dFullScreen or PresentationMode or QuietTime;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
}

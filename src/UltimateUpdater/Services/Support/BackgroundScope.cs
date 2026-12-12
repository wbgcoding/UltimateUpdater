namespace UltimateUpdater.Services.Support;

/// <summary>
/// Marks work the app starts by itself (a scheduled scan, an automatic update or cleanup run), so the tool
/// processes it starts run below normal priority and in Windows' efficiency mode and never make the PC stutter.
/// A run the user clicks is never marked: the user is waiting on it. Mirror of <c>ScanScope</c>: an async-local,
/// so the mark follows the work across awaits and thread hops, and a scope entered inside an async method does
/// not reach the method's caller.
/// </summary>
internal static class BackgroundScope
{
    private static readonly AsyncLocal<bool> Active = new();

    public static bool IsActive => Active.Value;

    public static IDisposable Enter()
    {
        var previous = Active.Value;
        Active.Value = true;
        return new Restore(previous);
    }

    /// <summary>
    /// Ends the mark for the code that follows, until the returned scope is disposed: work that outlives the automatic run
    /// that started it (the install loop) or answers a user click (Ask mode "Install now") must not inherit it.
    /// </summary>
    public static IDisposable Suppress()
    {
        var previous = Active.Value;
        Active.Value = false;
        return new Restore(previous);
    }

    private sealed class Restore(bool previous) : IDisposable
    {
        public void Dispose() => Active.Value = previous;
    }
}

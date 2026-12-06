using UltimateUpdater.Models.Settings;

namespace UltimateUpdater.Services.App;

/// <summary>
/// Decides at start whether the "Updated to x.y.z" window is due, from the version the settings last saw and the
/// version that is running now. The first start of a fresh install only records the version; the same or an older
/// version changes nothing (the highest version seen stays the mark).
/// </summary>
public static class WhatsNewGate
{
    /// <summary>
    /// Records the running version in <paramref name="ui"/> and returns the version the install came from when the window is
    /// due, otherwise null. The caller saves the settings.
    /// </summary>
    public static Version? Evaluate(UiSettings ui, string runningVersion)
    {
        if (!TryParse(runningVersion, out var running))
            return null;

        var previous = TryParse(ui.LastSeenVersion, out var seen) ? seen : null;
        if (previous is not null && running <= previous)
            return null;

        ui.LastSeenVersion = running.ToString(3);
        return previous;
    }

    /// <summary>Reads "1.2.0" or "1.2.0-beta.1+abc" as 1.2.0; anything else is not a version.</summary>
    internal static bool TryParse(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var core = text.Trim().TrimStart('v', 'V');
        var cut = core.IndexOfAny(['-', '+']);
        if (cut >= 0)
            core = core[..cut];

        if (!Version.TryParse(core, out var parsed))
            return false;

        version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0));
        return true;
    }
}

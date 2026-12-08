namespace UltimateUpdater.Services.Cleanup;

/// <summary>How the detail rows inside an open area are ordered. Default keeps the order the scan delivered them in.</summary>
public enum CleanupSortMode
{
    Default,
    SizeDescending,
    Name,
    AgeOldestFirst,
}

public static class CleanupSortModes
{
    /// <summary>What a fresh install shows: the biggest rows first, since those are what is worth cleaning.</summary>
    public const CleanupSortMode Fallback = CleanupSortMode.SizeDescending;

    /// <summary>The saved name back to a mode; anything unknown (a hand edit, a future version) falls back.</summary>
    public static CleanupSortMode Parse(string? saved) =>
        Enum.TryParse<CleanupSortMode>(saved, ignoreCase: false, out var mode) && Enum.IsDefined(mode) ? mode : Fallback;
}

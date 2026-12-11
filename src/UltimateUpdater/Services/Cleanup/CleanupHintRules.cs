namespace UltimateUpdater.Services.Cleanup;

/// <summary>What the quiet dot on the main window's cleanup button says.</summary>
public enum CleanupHintKind
{
    /// <summary>No dot.</summary>
    None,

    /// <summary>A measured cleanup could free a lot safely.</summary>
    FreeableSpace,

    /// <summary>The system drive is nearly full; takes priority over <see cref="FreeableSpace"/> in the wording.</summary>
    LowSpace,
}

/// <summary>
/// The pure decision behind the cleanup button's dot, apart from disk and window state so a test can drive every
/// branch. Both limits are strict: exactly at a threshold stays quiet.
/// </summary>
public static class CleanupHintRules
{
    /// <summary>A safe selected total at or above this many bytes is worth a nudge (2 GB).</summary>
    public const long FreeableThresholdBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Less than this many bytes free on the system drive is nearly full (10 GB).</summary>
    public const long LowFreeBytes = 10L * 1024 * 1024 * 1024;

    /// <summary>Less than this share of the system drive free is nearly full (10 %).</summary>
    public const double LowFreeFraction = 0.10;

    /// <param name="selectedBytes">The safe total the measured cleanup has ticked; 0 while nothing is measured.</param>
    /// <param name="freeBytes">Free bytes on the system drive, null when it cannot be read.</param>
    /// <param name="totalBytes">Size of the system drive, null when it cannot be read.</param>
    public static CleanupHintKind Evaluate(long selectedBytes, long? freeBytes, long? totalBytes)
    {
        if (IsNearlyFull(freeBytes, totalBytes))
            return CleanupHintKind.LowSpace;

        return selectedBytes >= FreeableThresholdBytes ? CleanupHintKind.FreeableSpace : CleanupHintKind.None;
    }

    private static bool IsNearlyFull(long? freeBytes, long? totalBytes)
    {
        if (freeBytes is not { } free || free < 0)
            return false;

        if (free < LowFreeBytes)
            return true;

        return totalBytes is { } total && total > 0 && (double)free / total < LowFreeFraction;
    }
}

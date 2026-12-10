using UltimateUpdater.Services.App;

namespace UltimateUpdater.ViewModels.Cleanup;

/// <summary>A duration for the cleanup window in whole minutes, the grain an estimate can honestly claim.</summary>
internal static class CleanupDurationText
{
    /// <param name="floorAtMinute">True for an estimate: anything shorter reads "1 min". False for a recorded time: it reads "under a minute".</param>
    internal static string Format(TimeSpan span, bool floorAtMinute)
    {
        var loc = LocalizationService.Instance;
        if (span < TimeSpan.FromMinutes(1) && !floorAtMinute)
            return loc["CleanupDurationUnderMinute"];

        var minutes = Math.Max(1, (int)Math.Round(span.TotalMinutes, MidpointRounding.AwayFromZero));
        return string.Format(loc["CleanupDurationMinutes"], minutes);
    }
}

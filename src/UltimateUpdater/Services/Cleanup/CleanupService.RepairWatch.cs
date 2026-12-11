using System.IO;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>
/// The stall watch of the DISM repair steps. A DISM that waits on a servicing lock (another servicing run,
/// a pending reboot) prints nothing for hours and holds the Windows Update scan up with it, so a step that
/// stays silent this long is ended cleanly and reported as timed out instead of waiting for the 4 h cap.
/// </summary>
public partial class CleanupService
{
    /// <summary>DISM redraws its percentage bar every few seconds, and even the slow phases of a
    /// RestoreHealth move within minutes; an hour of silence is a stall, not a slow disk.</summary>
    internal static readonly TimeSpan DismStallLimit = TimeSpan.FromHours(1);

    /// <summary>Test seam: the silence a DISM step may keep before it counts as stalled.</summary>
    internal TimeSpan DismStallTimeout { get; init; } = DismStallLimit;

    /// <summary>The silence limit for a repair tool, or null when it has none (sfc prints nothing between
    /// its phases by design, so only DISM is watched).</summary>
    internal TimeSpan? StallLimitFor(string exe) =>
        string.Equals(Path.GetFileNameWithoutExtension(exe), "dism", StringComparison.OrdinalIgnoreCase)
            ? DismStallTimeout
            : null;

    private static string Minutes(TimeSpan span) =>
        span.TotalMinutes >= 1 ? $"{span.TotalMinutes:0.#} min" : $"{span.TotalSeconds:0.#} s";
}

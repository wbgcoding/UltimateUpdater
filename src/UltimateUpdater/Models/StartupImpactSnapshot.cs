namespace UltimateUpdater.Models;

/// <summary>One program's measured start cost: the average over the latest boots Windows measured.</summary>
public sealed class StartupImpactItem
{
    /// <summary>The full image path, lower-cased.</summary>
    public string Path { get; set; } = string.Empty;

    public long CpuMs { get; set; }

    public long DiskBytes { get; set; }
}

/// <summary>
/// What a read of the Windows startup measurement files yields: at most <c>StartupInfoParser.MaxItems</c> programs and the
/// duration of the last boot, when the diagnostics log knows it. Crosses the elevated pipe and the service pipe, and is
/// what the app keeps in its cache file.
/// </summary>
public sealed class StartupImpactSnapshot
{
    public List<StartupImpactItem> Items { get; set; } = [];

    /// <summary>The last boot's duration in milliseconds; null when the diagnostics log could not be read.</summary>
    public long? LastBootMs { get; set; }
}

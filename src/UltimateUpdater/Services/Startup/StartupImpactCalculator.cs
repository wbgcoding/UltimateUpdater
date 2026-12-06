using System.IO;

namespace UltimateUpdater.Services.Startup;

internal readonly record struct StartupImpactAverage(double CpuMilliseconds, double DiskBytes);

internal static class StartupImpactCalculator
{
    private const int MediumCpuMilliseconds = 300;
    private const int HighCpuMilliseconds = 1000;
    private const int MediumDiskBytes = 300 * 1024;
    private const int HighDiskBytes = 3 * 1024 * 1024;

    /// <summary>Looks up an executable in averages keyed by lowercase full Windows paths.</summary>
    internal static StartupImpact Calculate(string? executablePath, IReadOnlyDictionary<string, StartupImpactAverage> averages)
    {
        if (executablePath is null || !Path.IsPathFullyQualified(executablePath))
            return StartupImpact.NotMeasured;

        var key = executablePath.Replace('/', '\\').ToLowerInvariant();
        return averages.TryGetValue(key, out var average) ? Calculate(average) : StartupImpact.NotMeasured;
    }

    internal static StartupImpact Calculate(StartupImpactAverage average)
    {
        var (cpu, disk) = average;
        if (!double.IsFinite(cpu) || !double.IsFinite(disk) || cpu < 0 || disk < 0)
            return StartupImpact.NotMeasured;

        if (cpu == 0 && disk == 0)
            return StartupImpact.None;
        if (cpu > HighCpuMilliseconds || disk > HighDiskBytes)
            return StartupImpact.High;
        if (cpu >= MediumCpuMilliseconds || disk >= MediumDiskBytes)
            return StartupImpact.Medium;

        return StartupImpact.Low;
    }
}

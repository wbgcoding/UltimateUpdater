using UltimateUpdater.Services.Startup;

namespace UltimateUpdater.Tests;

public class StartupImpactCalculatorTests
{
    private const int DiskMedium = 300 * 1024;
    private const int DiskHigh = 3 * 1024 * 1024;

    [Theory]
    [InlineData(0, 0, StartupImpact.None)]
    [InlineData(0.25, 0, StartupImpact.Low)]
    [InlineData(0, 0.25, StartupImpact.Low)]
    [InlineData(299.75, DiskMedium-0.25, StartupImpact.Low)]
    [InlineData(300, 0, StartupImpact.Medium)]
    [InlineData(0, DiskMedium, StartupImpact.Medium)]
    [InlineData(300.25, DiskMedium + 0.25, StartupImpact.Medium)]
    [InlineData(999.75, DiskHigh-0.25, StartupImpact.Medium)]
    [InlineData(1000, 0, StartupImpact.Medium)]
    [InlineData(0, DiskHigh, StartupImpact.Medium)]
    [InlineData(1000, DiskHigh, StartupImpact.Medium)]
    [InlineData(1000.25, 0, StartupImpact.High)]
    [InlineData(0, DiskHigh + 0.25, StartupImpact.High)]
    public void The_higher_of_the_cpu_and_disk_thresholds_sets_the_impact(
        double cpuMilliseconds, double diskBytes, StartupImpact expected)
    {
        Assert.Equal(expected, StartupImpactCalculator.Calculate(new StartupImpactAverage(cpuMilliseconds, diskBytes)));
    }

    [Theory]
    [InlineData(null, StartupImpact.NotMeasured)]
    [InlineData("tray.exe", StartupImpact.NotMeasured)]
    [InlineData(@"C:\Other\tray.exe", StartupImpact.NotMeasured)]
    [InlineData(@"C:\Apps\Example\tray.exe", StartupImpact.None)]
    [InlineData(@"C:/APPS/Example/Busy.exe", StartupImpact.High)]
    public void The_full_path_distinguishes_an_unmeasured_executable_from_a_measured_zero(
        string? executablePath, StartupImpact expected)
    {
        var averages = new Dictionary<string, StartupImpactAverage>(StringComparer.Ordinal)
        {
            [@"c:\apps\example\tray.exe"] = new(0, 0),
            [@"c:\apps\example\busy.exe"] = new(1200, 0),
        };

        Assert.Equal(expected, StartupImpactCalculator.Calculate(executablePath, averages));
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData(0, -1)]
    [InlineData(double.NaN, 0)]
    [InlineData(0, double.PositiveInfinity)]
    public void Invalid_measurements_are_unusable(double cpuMilliseconds, double diskBytes)
    {
        Assert.Equal(StartupImpact.NotMeasured,
            StartupImpactCalculator.Calculate(new StartupImpactAverage(cpuMilliseconds, diskBytes)));
    }
}

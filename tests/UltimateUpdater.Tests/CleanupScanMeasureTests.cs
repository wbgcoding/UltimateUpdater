using System.Diagnostics;
using System.IO;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Support;

namespace UltimateUpdater.Tests;

/// <summary>
/// Opt-in host measurement of the two slow cleanup pre-scans, read-only: the leftover-programs discovery and the
/// recycle bin enumeration. Does nothing unless the environment variable <c>UU_MEASURE</c> is <c>1</c>. Each
/// phase's time goes to the test output and is appended to <c>uu-measure-cleanup.txt</c> in the temp folder, with
/// the discovery's offers listed so a before/after run can be compared for the same result. Nothing is deleted
/// or written outside that file.
/// </summary>
[Trait("Layer", "Integration")]
public class CleanupScanMeasureTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("UU_MEASURE") == "1";

    [Fact]
    public void Time_the_leftover_programs_discovery_per_phase()
    {
        if (!Enabled)
            return;

        var lines = new List<string>();
        foreach (var background in new[] { false, true })
        {
            var timing = new ScanPhaseTimes();
            var watch = Stopwatch.StartNew();
            IReadOnlyList<LeftoverCandidate> offers;
            using (background ? BackgroundWork.Enter() : null)
                offers = AppDataLeftoverDiscovery.Discover(DateTimeOffset.UtcNow, CancellationToken.None, timing);

            lines.Add($"leftover-programs ({(background ? "background thread mode" : "normal")}): {watch.Elapsed.TotalSeconds:0.0} s, {offers.Count} offers");
            lines.AddRange(timing.Phases.Select(p => $"  {p.Phase}: {p.Total.TotalSeconds:0.00} s over {p.Count} run(s)"));
            if (!background)
                lines.AddRange(offers.Select(o => $"  offer {o.Path} {o.SizeBytes}").Order(StringComparer.Ordinal));
        }

        Report(lines);
    }

    [Fact]
    public void Time_the_recycle_bin_enumeration_per_drive()
    {
        if (!Enabled)
            return;

        var lines = new List<string>();
        var sid = RecycleBinScanner.TryGetOwnSid();
        if (sid is null)
        {
            Report(["recycle-bin: own SID unknown, nothing measured"]);
            return;
        }

        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            var folder = RecycleBinScanner.OwnBinFolder(drive.RootDirectory.FullName, sid);
            if (!Directory.Exists(folder))
            {
                lines.Add($"recycle-bin {drive.Name}: no bin folder");
                continue;
            }

            var listing = Stopwatch.StartNew();
            var indexFiles = Directory.EnumerateFiles(folder, "$I*", SearchOption.TopDirectoryOnly).Count();
            listing.Stop();

            var watch = Stopwatch.StartNew();
            var ok = RecycleBinScanner.TryEnumerate(drive.RootDirectory.FullName, sid, CancellationToken.None, out var items, out var skipped);
            watch.Stop();

            lines.Add($"recycle-bin {drive.Name}: listing {listing.Elapsed.TotalSeconds:0.00} s for {indexFiles} index files; " +
                      $"enumerate {watch.Elapsed.TotalSeconds:0.00} s, ok {ok}, {items.Count} items, {skipped} skipped, " +
                      $"{items.Sum(i => i.SizeBytes)} bytes");
        }

        Report(lines);
    }

    private void Report(IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
            output.WriteLine(line);

        File.AppendAllLines(Path.Combine(Path.GetTempPath(), "uu-measure-cleanup.txt"), lines);
    }
}

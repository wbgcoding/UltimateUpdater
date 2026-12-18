using System.Diagnostics;
using UltimateUpdater.Services.Cleanup.LargeItems;

namespace UltimateUpdater.Tests;

/// <summary>
/// A timing probe for the storage usage scan, off unless <c>UU_BENCH_ROOT</c> names a folder or drive. It scans the
/// root a few times and appends one line per run to the file named by <c>UU_BENCH_OUT</c> (default: next to the
/// test assembly). Read only.
/// </summary>
[Trait("Layer", "Integration")]
public sealed class LargeItemScanBenchmark
{
    [Fact]
    public async Task Scan_time_of_the_configured_root()
    {
        var root = Environment.GetEnvironmentVariable("UU_BENCH_ROOT");
        if (string.IsNullOrWhiteSpace(root))
            return;

        var outPath = Environment.GetEnvironmentVariable("UU_BENCH_OUT")
                      ?? Path.Combine(AppContext.BaseDirectory, "bench.txt");
        var runs = int.TryParse(Environment.GetEnvironmentVariable("UU_BENCH_RUNS"), out var n) ? n : 3;
        for (var i = 1; i <= runs; i++)
        {
            var clock = Stopwatch.StartNew();
            var workers = int.TryParse(Environment.GetEnvironmentVariable("UU_BENCH_WORKERS"), out var w) ? w : LargeItemScanner.DefaultParallelism;
            var report = await LargeItemScanner.ScanAsync(root, 100, workers, null, LargeItemProtection.IsProtected, CancellationToken.None);
            clock.Stop();
            File.AppendAllText(outPath,
                $"{DateTime.Now:s} root={root} workers={workers} run={i} ms={clock.ElapsedMilliseconds} files={report.Files.Count} folders={report.Folders.Count} unreadable={report.Unreadable} topFile={report.Files.FirstOrDefault()?.Bytes}{Environment.NewLine}");
        }
    }
}

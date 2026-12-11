using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources.Windows;

namespace UltimateUpdater.Tests;

/// <summary>
/// A Windows Update search that never answers (Windows servicing something else holds it) must end the
/// scan with a clear "busy" answer instead of waiting for hours, and must not pile a second stuck search on top.
/// </summary>
public class WindowsUpdateBusyTests
{
    private static async Task<List<UpdateItem>> Drain(WindowsUpdateSource source)
    {
        var items = new List<UpdateItem>();
        await foreach (var item in source.ScanAsync(CancellationToken.None))
            items.Add(item);
        return items;
    }

    private static WindowsUpdateSource Source(Func<CancellationToken, List<UpdateItem>> search, LoggingService? logging = null) =>
        new(logging ?? new LoggingService(), new FakeWindowsUpdateApi(), TimeProvider.System)
        {
            SearchTimeout = TimeSpan.FromMilliseconds(200),
            SearchOverride = search,
        };

    [Fact]
    public async Task A_search_that_never_answers_ends_the_scan_as_busy()
    {
        using var release = new ManualResetEventSlim();
        var lines = new List<string>();
        var source = Source(_ => { release.Wait(); return []; }, new LoggingService(lines.Add));

        try
        {
            var ex = await Assert.ThrowsAsync<WindowsUpdateBusyException>(() => Drain(source));

            Assert.Equal(TimeSpan.FromMilliseconds(200), ex.Waited);
            Assert.Contains(lines, l => l.Contains("windowsupdate: search started"));
            Assert.Contains(lines, l => l.Contains("Search given up"));
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task A_second_scan_while_the_first_search_still_hangs_fails_at_once()
    {
        using var release = new ManualResetEventSlim();
        var searches = 0;
        var source = Source(_ => { Interlocked.Increment(ref searches); release.Wait(); return []; });

        try
        {
            await Assert.ThrowsAsync<WindowsUpdateBusyException>(() => Drain(source));

            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Assert.ThrowsAsync<WindowsUpdateBusyException>(() => Drain(source));

            Assert.True(clock.Elapsed < TimeSpan.FromMilliseconds(150), "the repeat must not wait again");
            Assert.Equal(1, searches);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task Once_the_hung_search_has_returned_a_new_scan_runs_normally()
    {
        using var release = new ManualResetEventSlim();
        var searches = 0;
        var source = Source(_ =>
        {
            if (Interlocked.Increment(ref searches) == 1)
                release.Wait();
            return [];
        });

        await Assert.ThrowsAsync<WindowsUpdateBusyException>(() => Drain(source));
        release.Set();
        await Task.Delay(300);

        Assert.Empty(await Drain(source));
        Assert.Equal(2, searches);
    }
}

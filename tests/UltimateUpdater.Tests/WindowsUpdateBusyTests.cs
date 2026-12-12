using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources.Windows;

namespace UltimateUpdater.Tests;

/// <summary>
/// A Windows Update search that never answers (Windows servicing something else holds it) must end the
/// scan with a clear "busy" answer instead of waiting for hours, and must not pile a second stuck search on top.
/// </summary>
public class WindowsUpdateBusyTests
{
    private static async Task<List<UpdateItem>> Drain(WindowsUpdateSource source, CancellationToken token = default)
    {
        var items = new List<UpdateItem>();
        await foreach (var item in source.ScanAsync(token))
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

    [Fact]
    public async Task A_scan_stopped_by_the_user_leaves_its_search_behind_and_the_next_scan_does_not_start_another()
    {
        using var release = new ManualResetEventSlim();
        var searches = 0;
        var source = Source(_ => { Interlocked.Increment(ref searches); release.Wait(); return []; });
        using var stop = new CancellationTokenSource();

        try
        {
            var first = Drain(source, stop.Token);
            await Task.Delay(50);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

            await Assert.ThrowsAsync<WindowsUpdateBusyException>(() => Drain(source));

            Assert.Equal(1, searches);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task A_scan_after_a_stop_waits_for_the_search_left_behind_and_then_searches_afresh()
    {
        using var release = new ManualResetEventSlim();
        var searches = 0;
        var source = new WindowsUpdateSource(new LoggingService(), new FakeWindowsUpdateApi(), TimeProvider.System)
        {
            SearchTimeout = TimeSpan.FromSeconds(10),
            SearchOverride = _ =>
            {
                if (Interlocked.Increment(ref searches) == 1)
                    release.Wait();
                return [];
            },
        };
        using var stop = new CancellationTokenSource();

        var first = Drain(source, stop.Token);
        await Task.Delay(50);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        var second = Drain(source);
        await Task.Delay(100);
        Assert.False(second.IsCompleted, "the second scan waits for the first search");
        Assert.Equal(1, searches);

        release.Set();
        Assert.Empty(await second);
        Assert.Equal(2, searches);
    }
}

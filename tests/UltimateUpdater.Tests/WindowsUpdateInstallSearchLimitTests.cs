using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources.Windows;

namespace UltimateUpdater.Tests;

/// <summary>
/// The install-time search is bounded like the scan's: a search that hangs while Windows services itself ends the
/// install as "busy" within the limit, leaves the search cache alone and never stacks a second search.
/// </summary>
public class WindowsUpdateInstallSearchLimitTests
{
    private const string Offer = "IsInstalled=0 and IsHidden=0";
    private const string Guid1 = "f810c1cb-e548-4194-990e-7334879ceda0";

    private static UpdateItem Row() => new()
    {
        Id = $"{Guid1}:1",
        SourceId = "windowsupdate",
        Category = UpdateCategory.SystemAndDrivers,
        Name = "Some update",
    };

    private static WindowsUpdateSource SourceOver(FakeWindowsUpdateApi api, TimeSpan limit) =>
        new(new LoggingService(), api, TimeProvider.System) { SearchTimeout = limit };

    [Fact]
    public void A_search_that_never_answers_ends_the_install_as_busy_within_the_limit()
    {
        using var release = new ManualResetEventSlim();
        var api = new FakeWindowsUpdateApi { OnSearch = (_, _) => release.Wait() };
        var source = SourceOver(api, TimeSpan.FromMilliseconds(300));

        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var ex = Assert.Throws<WindowsUpdateBusyException>(() =>
                source.Install(Row(), new RecordingProgress(), CancellationToken.None));

            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), "the install must not wait for the hung search");
            Assert.Equal(TimeSpan.FromMilliseconds(300), ex.Waited);
            Assert.DoesNotContain(api.Calls, c => c.StartsWith("download:") || c.StartsWith("install:"));
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public void A_second_install_while_the_search_still_hangs_does_not_start_another_search()
    {
        using var release = new ManualResetEventSlim();
        var api = new FakeWindowsUpdateApi { OnSearch = (_, _) => release.Wait() };
        var source = SourceOver(api, TimeSpan.FromMilliseconds(200));

        try
        {
            Assert.Throws<WindowsUpdateBusyException>(() => source.Install(Row(), new RecordingProgress(), CancellationToken.None));
            Assert.Throws<WindowsUpdateBusyException>(() => source.Install(Row(), new RecordingProgress(), CancellationToken.None));

            Assert.Single(api.SearchCriteria);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task Stop_ends_a_hung_install_search_promptly()
    {
        using var release = new ManualResetEventSlim();
        var api = new FakeWindowsUpdateApi { OnSearch = (_, _) => release.Wait() };
        var source = SourceOver(api, TimeSpan.FromMinutes(5));
        using var stop = new CancellationTokenSource();

        try
        {
            var install = Task.Run(() => source.Install(Row(), new RecordingProgress(), stop.Token));
            await Task.Delay(100);
            await stop.CancelAsync();

            var clock = System.Diagnostics.Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => install);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public void A_timed_out_search_leaves_the_search_cache_untouched_and_a_later_install_recovers()
    {
        using var release = new ManualResetEventSlim();
        var calls = 0;
        var api = new FakeWindowsUpdateApi
        {
            OnSearch = (_, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    release.Wait();
            },
        };
        api.Offer(Offer, (Guid1, 1));
        var source = SourceOver(api, TimeSpan.FromMilliseconds(200));

        Assert.Throws<WindowsUpdateBusyException>(() => source.Install(Row(), new RecordingProgress(), CancellationToken.None));
        Assert.Equal(0, api.DisposedResults);

        release.Set();
        SpinWait.SpinUntil(() => api.DisposedResults == 1, TimeSpan.FromSeconds(5));
        Assert.Equal(1, api.DisposedResults);

        source.Install(Row(), new RecordingProgress(), CancellationToken.None);

        Assert.Contains("install:" + Guid1, api.Calls);
    }
}

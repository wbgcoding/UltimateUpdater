using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;
using UltimateUpdater.ViewModels.Main;

namespace UltimateUpdater.Tests;

/// <summary>Each source's scan is timed with the injected clock, and the pill tooltip words that time.</summary>
public class ScanOrchestratorDurationTests
{
    /// <summary>A clock that only moves when a test says so, counting milliseconds.</summary>
    private sealed class SteppedClock : TimeProvider
    {
        private long _milliseconds;

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Interlocked.Read(ref _milliseconds);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _milliseconds, (long)by.TotalMilliseconds);
    }

    /// <summary>Finds one row, and the clock moves while it scans.</summary>
    private sealed class SlowSource(string id, SteppedClock clock, TimeSpan takes) : IUpdateSource
    {
        public string Id => id;

        public UpdateCategory Category => UpdateCategory.Software;

        public SourceTier Tier => SourceTier.A;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public async IAsyncEnumerable<UpdateItem> ScanAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            clock.Advance(takes);
            await Task.Yield();
            yield return new UpdateItem
            {
                Id = "a", SourceId = id, Category = UpdateCategory.Software, Name = "A",
                InstalledVersion = "1", AvailableVersion = "2",
            };
        }

        public Task InstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    [Fact]
    public async Task Duration_is_measured_per_source()
    {
        var clock = new SteppedClock();
        var sources = new IUpdateSource[]
        {
            new SlowSource("fast", clock, TimeSpan.FromMilliseconds(0)),
            new SlowSource("slow", clock, TimeSpan.FromSeconds(2.5)),
        };
        var done = new Dictionary<string, ProviderStatus>();
        // Run one at a time so each source's window holds only its own clock step.
        var orchestrator = new ScanOrchestrator(sources, new LoggingService(), maxParallelSources: () => 1, timeProvider: clock);
        orchestrator.ProviderStatusChanged += status =>
        {
            if (status.State == ProviderScanState.Done)
                lock (done)
                    done[status.SourceId] = new ProviderStatus
                    {
                        SourceId = status.SourceId, State = status.State, Duration = status.Duration, CheckedAt = status.CheckedAt,
                    };
        };

        await orchestrator.RunAsync(CancellationToken.None);

        Assert.Equal(TimeSpan.Zero, done["fast"].Duration);
        Assert.Equal(TimeSpan.FromSeconds(2.5), done["slow"].Duration);
        Assert.NotNull(done["slow"].CheckedAt);
    }

    [Fact]
    public void The_tooltip_words_the_duration_in_seconds_below_a_minute_and_minutes_above()
    {
        var loc = LocalizationService.Instance;
        string Took(TimeSpan span) => string.Format(loc["PillDuration"], ProviderStatusViewModel.FormatDuration(span));

        var pill = new ProviderStatusViewModel("winget");
        pill.Apply(new ProviderStatus { SourceId = "winget", State = ProviderScanState.Done, Duration = TimeSpan.FromSeconds(3.5) });
        Assert.Contains(Took(TimeSpan.FromSeconds(3.5)), pill.TooltipText);
        Assert.Contains(string.Format(loc["DurationSeconds"], 3.5.ToString("0.#", System.Globalization.CultureInfo.CurrentUICulture)), pill.TooltipText);

        pill.Apply(new ProviderStatus { SourceId = "winget", State = ProviderScanState.Done, Duration = TimeSpan.FromSeconds(42.4) });
        Assert.Contains(string.Format(loc["DurationSeconds"], "42"), pill.TooltipText);

        pill.Apply(new ProviderStatus { SourceId = "winget", State = ProviderScanState.Done, Duration = TimeSpan.FromSeconds(125) });
        Assert.Contains(string.Format(loc["DurationMinutes"], 2, 5), pill.TooltipText);

        // Not finished: no duration line.
        pill.Apply(new ProviderStatus { SourceId = "winget", State = ProviderScanState.Done });
        Assert.DoesNotContain(string.Format(loc["PillDuration"], string.Empty).Trim(), pill.TooltipText);
    }
}

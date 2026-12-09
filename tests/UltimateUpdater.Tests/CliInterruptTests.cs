using UltimateUpdater.Models;
using UltimateUpdater.Services.Cli;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>Ctrl+C and a closing console cancel the command line run through its token.</summary>
public sealed class CliInterruptTests : IDisposable
{
    private readonly CliTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Theory]
    [InlineData(0u, true)]
    [InlineData(1u, true)]
    [InlineData(2u, false)]
    [InlineData(5u, false)]
    [InlineData(6u, false)]
    public void A_control_event_cancels_the_token_and_only_ctrl_c_and_break_are_taken_over(uint ctrlType, bool handled)
    {
        using var interrupt = new CliInterrupt(register: false);

        Assert.False(interrupt.Token.IsCancellationRequested);
        Assert.Equal(handled, interrupt.Handle(ctrlType));
        Assert.True(interrupt.Token.IsCancellationRequested);
    }

    [Fact]
    public void An_unknown_control_event_leaves_the_token_alone()
    {
        using var interrupt = new CliInterrupt(register: false);

        Assert.False(interrupt.Handle(99));
        Assert.False(interrupt.Token.IsCancellationRequested);
    }

    [Fact]
    public void A_control_event_after_the_run_ended_is_harmless()
    {
        var interrupt = new CliInterrupt(register: false);
        interrupt.Dispose();

        var ex = Record.Exception(() => interrupt.Handle(0));

        Assert.Null(ex);
    }

    [Fact]
    public async Task Ctrl_c_during_a_scan_stops_the_run_with_exit_1()
    {
        var source = new BlockingSource();
        var runner = _kit.Runner([new CliTestKit.FakeSource("npm"), source]);
        using var interrupt = new CliInterrupt(register: false);

        var run = _kit.RunAsync(runner, interrupt.Token, "--list");
        await source.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        interrupt.Handle(0);
        var code = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(CliRunner.ExitFailed, code);
        Assert.Contains("stopped", _kit.Output.Errors);
    }

    /// <summary>A source whose scan never ends by itself: only the token frees it.</summary>
    private sealed class BlockingSource : IUpdateSource
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Id => "blocked";

        public UpdateCategory Category => UpdateCategory.DeveloperTools;

        public SourceTier Tier => SourceTier.A;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public async IAsyncEnumerable<UpdateItem> ScanAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            yield break;
        }

        public Task InstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}

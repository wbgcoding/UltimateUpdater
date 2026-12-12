using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>The one second attempt at files another program held during the pass: the same gates as the first pass, never a delete by a remembered path alone.</summary>
[Trait("Layer", "Integration")]
public class CleanupLockedRetryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wu-retry-" + Guid.NewGuid());
    private readonly string _outside = Path.Combine(Path.GetTempPath(), "wu-retry-outside-" + Guid.NewGuid());
    private readonly CleanupService _service = new(new LoggingService());

    public CleanupLockedRetryTests()
    {
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
        try { Directory.Delete(_outside, recursive: true); } catch (IOException) { }
    }

    private CleanupTarget Target() =>
        new("retry-target", "x", "y", CleanupKind.Directories, DefaultEnabled: true,
            RiskLevel: CleanupRiskLevel.Safe, ConsequenceKey: "x")
        {
            Directories = [_root],
        };

    private static string Write(string directory, string name, int length)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, new byte[length]);
        return path;
    }

    private Task<CleanupOutcome> FirstPass() => _service.CleanAsync(Target(), progress: null, CancellationToken.None);

    [Fact]
    public async Task A_file_held_during_the_pass_is_listed_and_a_released_one_goes_on_the_retry()
    {
        var free = Write(_root, "free.tmp", 4096);
        var busy = Write(_root, "busy.tmp", 8192);
        var held = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            var first = await FirstPass();

            Assert.False(File.Exists(free));
            Assert.True(File.Exists(busy));
            Assert.Equal(1, first.SkippedFiles);
            Assert.Equal(busy, Assert.Single(first.InUsePaths!));

            held.Dispose();
            var retry = await _service.RetryInUseAsync(Target(), first.InUsePaths!, CancellationToken.None);
            var merged = retry.ApplyTo(first);

            Assert.False(File.Exists(busy));
            Assert.Equal(first.FreedBytes + retry.FreedBytes, merged.FreedBytes);
            Assert.True(retry.FreedBytes > 0);
            Assert.Equal(first.DeletedFiles + 1, merged.DeletedFiles);
            Assert.Equal(0, merged.SkippedFiles);
            Assert.Equal(0, merged.SkippedBytes);
            Assert.Null(merged.InUsePaths);
        }
        finally
        {
            held.Dispose();
        }
    }

    [Fact]
    public async Task A_retry_waits_at_a_closed_pause_gate_and_deletes_nothing_until_it_is_resumed()
    {
        var busy = Write(_root, "busy.tmp", 8192);
        var held = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            var first = await FirstPass();
            held.Dispose();

            var gate = new Services.Install.PauseGate();
            gate.Pause();
            var retry = _service.RetryInUseAsync(Target(), first.InUsePaths!, CancellationToken.None, pause: gate);

            await Task.Delay(500);
            Assert.False(retry.IsCompleted);
            Assert.True(File.Exists(busy));

            gate.Resume();
            var result = await retry.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.False(File.Exists(busy));
            Assert.Equal(1, result.DeletedFiles);
        }
        finally
        {
            held.Dispose();
        }
    }

    [Fact]
    public async Task A_file_still_held_at_the_retry_stays_skipped()
    {
        var busy = Write(_root, "busy.tmp", 8192);
        using var held = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None);

        var first = await FirstPass();
        var retry = await _service.RetryInUseAsync(Target(), first.InUsePaths!, CancellationToken.None);
        var merged = retry.ApplyTo(first);

        Assert.True(File.Exists(busy));
        Assert.Equal(0, retry.DeletedFiles);
        Assert.Equal(0, retry.FreedBytes);
        Assert.Equal(first.SkippedFiles, merged.SkippedFiles);
        Assert.Equal(first.SkippedBytes, merged.SkippedBytes);
    }

    [Fact]
    public async Task The_retry_refuses_a_path_outside_the_targets_folders()
    {
        var planted = Write(_outside, "precious.dat", 2048);
        var inside = Write(_root, "inside.tmp", 2048);

        var retry = await _service.RetryInUseAsync(Target(), [planted, @"..\..\nowhere.txt"], CancellationToken.None);

        Assert.True(File.Exists(planted));
        Assert.True(File.Exists(inside));
        Assert.Equal(default, retry);
    }

    [Fact]
    public async Task A_path_that_leaves_the_root_by_dots_is_refused()
    {
        var planted = Write(_outside, "precious.dat", 2048);
        var sneaky = Path.Combine(_root, "..", Path.GetFileName(_outside), "precious.dat");

        var retry = await _service.RetryInUseAsync(Target(), [sneaky], CancellationToken.None);

        Assert.True(File.Exists(planted));
        Assert.Equal(default, retry);
    }

    [Fact]
    public async Task The_retry_keeps_a_file_the_age_rule_protects()
    {
        var young = Write(_root, "young.tmp", 2048);
        var target = Target() with { MinFileAge = TimeSpan.FromDays(1) };

        var retry = await _service.RetryInUseAsync(target, [young], CancellationToken.None);

        Assert.True(File.Exists(young));
        Assert.Equal(0, retry.DeletedFiles);
    }

    [Fact]
    public async Task The_retry_keeps_a_file_the_user_unticked()
    {
        var kept = Write(_root, "keep.tmp", 2048);

        var retry = await _service.RetryInUseAsync(
            Target(), [kept], CancellationToken.None, excludedEntryPaths: [_root]);

        Assert.True(File.Exists(kept));
        Assert.Equal(0, retry.DeletedFiles);
    }

    [Fact]
    public async Task The_workers_single_retry_waits_and_frees_a_file_released_meanwhile()
    {
        var busy = Write(_root, "busy.tmp", 8192);
        var held = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None);
        var previousDelay = CleanupService.RetryDelay;
        CleanupService.RetryDelay = TimeSpan.Zero;
        CleanupService.BeforeRetryForTest.Value = () => held.Dispose();
        try
        {
            var first = await FirstPass();
            var merged = await _service.RetryInUseOnceAsync(
                Target(), first, excludedEntryPaths: null, recycleInsteadOfDelete: false, CancellationToken.None);

            Assert.False(File.Exists(busy));
            Assert.Equal(0, merged.SkippedFiles);
            Assert.True(merged.FreedBytes > first.FreedBytes);
        }
        finally
        {
            CleanupService.BeforeRetryForTest.Value = null;
            CleanupService.RetryDelay = previousDelay;
            held.Dispose();
        }
    }
}

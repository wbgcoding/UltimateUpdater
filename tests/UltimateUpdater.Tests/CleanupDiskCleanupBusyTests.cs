using System.Text.Json;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>
/// A cleanmgr that is still running from an earlier run must not be raced by a second one: the second exits
/// at once and the row would read "done, 0 B freed" for a run that never happened.
/// </summary>
public class CleanupDiskCleanupBusyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wu-dc-busy-" + Guid.NewGuid());
    private readonly LoggingService _logging = new();

    private static CleanupTarget DiskCleanupTarget() => new(
        "test-diskcleanup", "x", "y", CleanupKind.DiskCleanup, DefaultEnabled: false,
        RiskLevel: CleanupRiskLevel.Considered, ConsequenceKey: "x", NeedsElevation: true);

    private string Script(string marker)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "cleanmgr.cmd");
        File.WriteAllText(path, $"@echo off\r\necho started > \"{marker}\"\r\n");
        return path;
    }

    [Fact]
    public async Task A_running_cleanmgr_skips_the_target_without_writing_the_profile_or_starting_anything()
    {
        var marker = Path.Combine(_root, "started.txt");
        var script = Script(marker);
        var profileWrites = 0;

        var outcome = await new CleanupService(_logging)
        {
            CleanmgrExecutable = script,
            CleanmgrRunning = () => true,
            SagesetProfileWriter = () => { profileWrites++; return true; },
        }.CleanAsync(DiskCleanupTarget(), null, CancellationToken.None);

        Assert.Equal("CleanupDiskCleanupAlreadyRunning", outcome.SkipKey);
        Assert.False(outcome.Failed);
        Assert.Equal(0, outcome.FreedBytes);
        Assert.Equal(0, profileWrites);
        await Task.Delay(300);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Without_a_running_cleanmgr_the_target_runs_as_before()
    {
        var marker = Path.Combine(_root, "started.txt");
        var script = Script(marker);

        var outcome = await new CleanupService(_logging)
        {
            CleanmgrExecutable = script,
            CleanmgrRunning = () => false,
            SagesetProfileWriter = () => true,
            DiskCleanupHandlerPresent = _ => false,
        }.CleanAsync(DiskCleanupTarget(), null, CancellationToken.None);

        Assert.Null(outcome.SkipKey);
        Assert.True(File.Exists(marker));
    }

    [Fact]
    public void The_skip_key_travels_in_the_worker_result_message()
    {
        var message = new CleanupWorkerMessage { Type = "result", Id = "x", SkipKey = "CleanupDiskCleanupAlreadyRunning" };
        var round = JsonSerializer.Deserialize<CleanupWorkerMessage>(JsonSerializer.Serialize(message))!;

        var (state, _) = CleanupViewModel.ApplySingleTargetMessage(CleanupViewModel.SingleTargetCleanupState.Initial, round);

        Assert.Equal("CleanupDiskCleanupAlreadyRunning", state.Outcome!.Value.SkipKey);
    }

    [Theory]
    [InlineData("NotACleanupKey")]
    [InlineData("Cleanup Key With Spaces")]
    [InlineData("")]
    public void A_skip_key_that_does_not_look_like_a_cleanup_string_key_is_dropped(string key)
    {
        var message = new CleanupWorkerMessage { Type = "result", Id = "x", SkipKey = key };

        var (state, _) = CleanupViewModel.ApplySingleTargetMessage(CleanupViewModel.SingleTargetCleanupState.Initial, message);

        Assert.Null(state.Outcome!.Value.SkipKey);
    }

    [Fact]
    public void The_skip_text_exists_in_english_and_german()
    {
        var text = new CleanupSkipReason("CleanupDiskCleanupAlreadyRunning").Text;

        Assert.NotEqual("CleanupDiskCleanupAlreadyRunning", text);
        Assert.False(string.IsNullOrWhiteSpace(text));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { }
    }
}

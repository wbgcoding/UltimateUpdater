using System.IO;
using System.Text.Json;
using UltimateUpdater.Services.Cleanup;
using UltimateUpdater.Services.Elevation;

namespace UltimateUpdater.Tests;

/// <summary>
/// The kind of an elevated cleanup job decides its lane, its exclusivity and its contention group, so the payload's
/// command must belong to it: a caller cannot pick a lighter kind for heavier work.
/// </summary>
public class CleanupJobKindTests
{
    [Theory]
    [InlineData("cleanup-leftovers-quarantine", "leftovers-quarantine", true)]
    [InlineData("cleanup-leftovers-quarantine", "clean", false)]
    [InlineData("cleanup-leftovers-quarantine", "scan", false)]
    [InlineData("cleanup-leftovers-quarantine", "leftovers", false)]
    [InlineData("cleanup", "leftovers-quarantine", false)]
    [InlineData("cleanup", "scan", true)]
    [InlineData("cleanup", "clean", true)]
    [InlineData("cleanup", "analyze", true)]
    [InlineData("cleanup", "leftovers", true)]
    [InlineData("cleanup-repair", "leftovers-quarantine", false)]
    [InlineData("cleanup-repair", "clean", true)]
    [InlineData("cleanup-registry", "leftovers", false)]
    [InlineData("cleanup-defrag", "analyze", false)]
    [InlineData("cleanup-diskcleanup", "scan", true)]
    [InlineData("cleanup", "", false)]
    [InlineData("cleanup", null, false)]
    [InlineData("install", "clean", false)]
    public void A_command_is_accepted_only_by_the_kinds_it_belongs_to(string kind, string? command, bool expected) =>
        Assert.Equal(expected, CleanupWorker.CommandMatchesKind(kind, command));

    private static async Task<List<string?>> RunAsync(string kind, string command)
    {
        var job = new ElevatedJob
        {
            Id = "job-1",
            Kind = kind,
            Payload = JsonSerializer.SerializeToElement(new { command, language = "en", selectedLeftoverPaths = Array.Empty<string>() }),
        };

        using var stream = new MemoryStream();
        var writer = new StreamWriter(stream) { AutoFlush = true };
        await ElevatedWorker.RunCleanupAsync(job, writer, new LoggingService(), new ElevatedWorker.JobControl());

        return System.Text.Encoding.UTF8.GetString(stream.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.GetProperty("payload").GetProperty("type").GetString())
            .ToList();
    }

    [Fact]
    public async Task The_quarantine_kind_with_a_clean_command_does_nothing_but_answer_done() =>
        Assert.Equal(["done"], await RunAsync(CleanupWorker.LeftoverQuarantineKind, "clean"));

    [Fact]
    public async Task The_quarantine_command_on_the_plain_cleanup_kind_does_nothing_but_answer_done() =>
        Assert.Equal(["done"], await RunAsync("cleanup", CleanupWorker.LeftoverQuarantineCommand));

    [Fact]
    public async Task The_quarantine_command_on_the_quarantine_kind_runs_and_answers_with_its_result()
    {
        // No paths: the move returns at once and touches neither the machine nor a quarantine folder.
        var types = await RunAsync(CleanupWorker.LeftoverQuarantineKind, CleanupWorker.LeftoverQuarantineCommand);

        Assert.Equal("result", types[0]);
        Assert.Equal("done", types[^1]);
    }
}

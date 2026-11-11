using System.IO;
using System.Text.Json;
using UltimateUpdater.Services;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A target that throws in the elevated worker must still be answered with a result line.</summary>
public class CleanupWorkerFailureResultTests
{
    private sealed class ThrowingService(LoggingService logging, Exception toThrow) : CleanupService(logging)
    {
        public override Task<CleanupOutcome> CleanAsync(
            CleanupTarget target, IProgress<CleanupProgress>? progress, CancellationToken cancellationToken,
            PauseGate? pause = null, Models.Settings.RegistryCleanupSettings? registrySettings = null,
            IReadOnlyCollection<string>? selectedLeftoverPaths = null,
            IReadOnlyList<RegistryFinding>? registryFindings = null,
            IReadOnlyCollection<string>? excludedEntryPaths = null,
            bool recycleInsteadOfDelete = false, int recycleBinMinAgeDays = 0,
            IReadOnlyCollection<string>? selectedDriverDeviceInstanceIds = null,
            IReadOnlyCollection<string>? selectedDriverPackageNames = null,
            IReadOnlyCollection<string>? selectedPythonVersionPaths = null,
            IReadOnlyCollection<string>? confirmedEntryPaths = null) =>
            throw toThrow;
    }

    private static async Task<List<JsonElement>> RunAsync(Exception toThrow)
    {
        var logging = new LoggingService();
        var command = new CleanupCommand { Command = "clean", Language = "en", TargetIds = ["old-python-versions"] };

        using var stream = new MemoryStream();
        var writer = new StreamWriter(stream) { AutoFlush = true };
        await CleanupWorker.RunCommandAsync(
            command, writer, "job-1", logging, CancellationToken.None, new PauseGate(),
            new ThrowingService(logging, toThrow));

        var lines = System.Text.Encoding.UTF8.GetString(stream.ToArray())
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return lines.Select(l => JsonDocument.Parse(l).RootElement.GetProperty("payload").Clone()).ToList();
    }

    [Fact]
    public async Task A_failing_target_sends_a_failed_result_before_done()
    {
        var payloads = await RunAsync(new IOException("boom"));
        var types = payloads.Select(p => p.GetProperty("type").GetString()).ToList();

        var result = payloads.Single(p => p.GetProperty("type").GetString() == "result");
        Assert.Equal("old-python-versions", result.GetProperty("id").GetString());
        Assert.True(result.GetProperty("failed").GetBoolean());
        Assert.True(types.IndexOf("result") < types.IndexOf("done"));
    }

    [Fact]
    public async Task A_stopped_target_sends_a_stopped_result_before_done()
    {
        var payloads = await RunAsync(new OperationCanceledException());
        var types = payloads.Select(p => p.GetProperty("type").GetString()).ToList();

        var result = payloads.Single(p => p.GetProperty("type").GetString() == "result");
        Assert.Equal("old-python-versions", result.GetProperty("id").GetString());
        Assert.True(result.GetProperty("stopped").GetBoolean());
        Assert.True(types.IndexOf("result") < types.IndexOf("done"));
    }
}

using UltimateUpdater.Models;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>Every history entry of one install run carries the run's id, and a line written before the field existed still loads.</summary>
public sealed class HistoryRunIdTests : IDisposable
{
    private readonly string _dir = TestTempRun.Create("wu-history-runid-");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class QuietSource(string id, string? failFor = null) : IUpdateSource
    {
        public string Id => id;

        public UpdateCategory Category => UpdateCategory.DeveloperTools;

        public SourceTier Tier => SourceTier.A;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public IAsyncEnumerable<UpdateItem> ScanAsync(CancellationToken cancellationToken) => AsyncEnumerable.Empty<UpdateItem>();

        public Task InstallAsync(UpdateItem item, IProgress<Models.InstallProgress> progress, CancellationToken cancellationToken) =>
            item.Id == failFor ? throw new InvalidOperationException("stub failure") : Task.CompletedTask;
    }

    private static UpdateItem Item(string id, string source) => new()
    {
        Id = id,
        Name = id,
        SourceId = source,
        InstalledVersion = "1.0",
        AvailableVersion = "2.0",
        Category = UpdateCategory.DeveloperTools,
    };

    [Fact]
    public async Task Entries_of_one_run_share_the_id()
    {
        var logging = new LoggingService();
        var settings = new SettingsService(logging, Path.Combine(_dir, "settings.json"));
        var history = new HistoryService(logging, Path.Combine(_dir, "history.jsonl"));
        var queue = new InstallQueue([new QuietSource("npm", failFor: "broken"), new QuietSource("pip")], settings, history, logging);

        await queue.RunAsync([Item("one", "npm"), Item("broken", "npm"), Item("two", "pip")], CancellationToken.None, runId: "run-a");
        await queue.RunAsync([Item("three", "pip")], CancellationToken.None, runId: "run-b");
        await queue.RunAsync([Item("four", "pip")], CancellationToken.None);

        var entries = history.Read();
        Assert.Equal(["run-a"], entries.Where(e => e.ItemId is "one" or "broken" or "two").Select(e => e.RunId).Distinct());
        Assert.Contains(entries, e => e.ItemId == "broken" && !e.Success);
        Assert.Equal("run-b", entries.Single(e => e.ItemId == "three").RunId);
        Assert.Null(entries.Single(e => e.ItemId == "four").RunId);
    }

    [Fact]
    public void The_id_survives_a_write_and_read_round_trip()
    {
        var history = new HistoryService(new LoggingService(), Path.Combine(_dir, "round.jsonl"));
        history.Append(HistoryEntry.ForItem(Item("a", "npm"), InstallAction.Install, success: true, error: null, runId: "abc"));

        Assert.Equal("abc", history.Read().Single().RunId);
    }

    [Fact]
    public void Old_entries_load_without_an_id()
    {
        var path = Path.Combine(_dir, "old.jsonl");
        File.WriteAllText(
            path,
            "{\"timestamp\":\"2026-01-02T03:04:05+00:00\",\"sourceId\":\"npm\",\"itemId\":\"eslint\",\"name\":\"eslint\",\"success\":true}\n");

        var entry = new HistoryService(new LoggingService(), path).Read().Single();

        Assert.Null(entry.RunId);
        Assert.Equal("eslint", entry.ItemId);
    }
}

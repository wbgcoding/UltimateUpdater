using UltimateUpdater.Models;
using UltimateUpdater.Services.Cli;
using UltimateUpdater.Services.Sources;

namespace UltimateUpdater.Tests;

/// <summary>Shared pieces of the command line tests: a recording output, fake sources, and a runner wired to a temp folder.</summary>
internal sealed class CliTestKit : IDisposable
{
    public string Dir { get; } = TestTempRun.Create("uu-cli-");

    public RecordingOutput Output { get; } = new();

    public LoggingService Logging { get; } = new();

    public SettingsService Settings { get; }

    public HistoryService History { get; }

    public CliTestKit()
    {
        Settings = new SettingsService(Logging, Path.Combine(Dir, "settings.json"));
        History = new HistoryService(Logging, Path.Combine(Dir, "history.jsonl"));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    public static UpdateItem Item(
        string source, string id, string name, string installed = "1.0", string available = "2.0",
        SourceTier tier = SourceTier.A, DateTimeOffset? published = null, bool critical = false, string? openTarget = null) => new()
        {
            Id = id,
            SourceId = source,
            Name = name,
            InstalledVersion = installed,
            AvailableVersion = available,
            Category = UpdateCategory.DeveloperTools,
            Tier = tier,
            PublishDate = published,
            IsCritical = critical,
            OpenTarget = openTarget,
        };

    /// <summary>A runner over a real scan of the given fake sources (and, when given, a real install queue over them).</summary>
    public CliRunner Runner(
        IReadOnlyList<IUpdateSource> sources, bool withQueue = false, TimeProvider? time = null, Func<IReadOnlyList<string>>? runningProcesses = null)
    {
        var orchestrator = new ScanOrchestrator(sources, Logging, _ => true);
        return new CliRunner(Output, Logging, new CliServices
        {
            Settings = Settings,
            History = History,
            Scan = orchestrator,
            Queue = withQueue ? new InstallQueue(sources, Settings, History, Logging, null, isMockSession: true) : null,
            Blockers = withQueue ? new Services.Install.InstallBlockers(runningProcessNames: runningProcesses ?? (() => [])) : null,
            Time = time ?? TimeProvider.System,
        });
    }

    public Task<int> RunAsync(CliRunner runner, params string[] args) => RunAsync(runner, CancellationToken.None, args);

    public Task<int> RunAsync(CliRunner runner, CancellationToken cancellationToken, params string[] args)
    {
        var parsed = CliArguments.Parse(args);
        Assert.NotNull(parsed.Command);
        return runner.RunAsync(parsed.Command!, cancellationToken);
    }

    public sealed class RecordingOutput : ICliOutput
    {
        public List<string> Lines { get; } = [];

        public List<string> Errors { get; } = [];

        public void WriteLine(string line) => Lines.Add(line);

        public void WriteErrorLine(string line) => Errors.Add(line);
    }

    /// <summary>A source that delivers fixed rows, can fail its scan, and records or fails what it is asked to install.</summary>
    public sealed class FakeSource(string id, IReadOnlyList<UpdateItem>? items = null, string? scanFailure = null) : IUpdateSource
    {
        public List<string> Installed { get; } = [];

        public HashSet<string> FailInstall { get; } = [];

        public HashSet<string> NotApplicableInstall { get; } = [];

        public string Id => id;

        public UpdateCategory Category => UpdateCategory.DeveloperTools;

        public SourceTier Tier => SourceTier.A;

        public Task<bool> IsAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        public async IAsyncEnumerable<UpdateItem> ScanAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (scanFailure is not null)
                throw new InvalidOperationException(scanFailure);

            foreach (var item in items ?? [])
                yield return item;
        }

        public Task InstallAsync(UpdateItem item, IProgress<InstallProgress> progress, CancellationToken cancellationToken)
        {
            lock (Installed)
                Installed.Add(item.Id);

            if (NotApplicableInstall.Contains(item.Id))
                throw new NotApplicableException("no version fits");

            return FailInstall.Contains(item.Id) ? throw new InvalidOperationException("stub failure") : Task.CompletedTask;
        }
    }
}

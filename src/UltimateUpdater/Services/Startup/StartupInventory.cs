namespace UltimateUpdater.Services.Startup;

/// <summary>
/// Also the source for the uninstaller's leftovers and startup view. Call <see cref="ReadAppsAsync"/>,
/// <see cref="ReadServicesAsync"/>, or <see cref="ReadTasksAsync"/> and filter by executable folder.
/// </summary>
public interface IStartupInventory
{
    Task<IReadOnlyList<StartupEntry>> ReadAppsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<StartupEntry>> ReadServicesAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<StartupEntry>> ReadTasksAsync(CancellationToken cancellationToken);

    /// <summary>The tasks and how many the read could not open without administrator rights (0 when the source cannot tell).</summary>
    async Task<(IReadOnlyList<StartupEntry> Entries, int Unreadable)> ReadTasksWithUnreadableAsync(CancellationToken cancellationToken) =>
        (await ReadTasksAsync(cancellationToken).ConfigureAwait(false), 0);
}

public sealed class StartupInventory(LoggingService logging) : IStartupInventory
{
    private readonly Lazy<StartupAppReader> _apps = new(() => new StartupAppReader(logging));
    private readonly ServiceReader _services = new(logging);
    private readonly ScheduledTaskReader _tasks = new(logging);

    public Task<IReadOnlyList<StartupEntry>> ReadAppsAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Classify(_apps.Value.Read(cancellationToken), cancellationToken), cancellationToken);

    public Task<IReadOnlyList<StartupEntry>> ReadServicesAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Classify(_services.Read(cancellationToken), cancellationToken), cancellationToken);

    public async Task<IReadOnlyList<StartupEntry>> ReadTasksAsync(CancellationToken cancellationToken) =>
        (await ReadTasksWithSummaryAsync(cancellationToken).ConfigureAwait(false)).Entries;

    async Task<(IReadOnlyList<StartupEntry> Entries, int Unreadable)> IStartupInventory.ReadTasksWithUnreadableAsync(CancellationToken cancellationToken)
    {
        var result = await ReadTasksWithSummaryAsync(cancellationToken).ConfigureAwait(false);
        return (result.Entries, result.UnreadableCount);
    }

    internal Task<ScheduledTaskReadResult> ReadTasksWithSummaryAsync(CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var result = await _tasks.ReadAsync(cancellationToken).ConfigureAwait(false);
            return result with { Entries = Classify(result.Entries, cancellationToken) };
        }, cancellationToken);

    private static IReadOnlyList<StartupEntry> Classify(IReadOnlyList<StartupEntry> entries, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var windowsDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows,
            Environment.SpecialFolderOption.DoNotVerify);
        var classified = new StartupEntry[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            classified[index] = StartupRiskClassifier.Classify(entries[index], windowsDirectory);
        }

        return classified;
    }
}

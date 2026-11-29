using UltimateUpdater.Services.Sources.Windows;
using UltimateUpdater.Services.Uninstall;

namespace UltimateUpdater.Tests;

/// <summary>The listing read: the rating keeps the entries' order although it plans several at once, and the inventory's
/// three readers run side by side instead of one after the other.</summary>
public class UninstallerBackendReadTests
{
    private sealed class SlowProbe : IUninstallFileProbe
    {
        public bool FileExists(string path)
        {
            Thread.Sleep(1);
            return false;
        }

        public byte[]? ReadHead(string path, int count) => null;

        public bool IsTrustedForElevation(string path) => true;
    }

    [Fact]
    public void Rating_keeps_the_order_of_the_entries()
    {
        var entries = Enumerable.Range(0, 300).Select(index => new InstalledProgramEntry
        {
            Key = $@"HKLM\Uninstall\App{index:D3}",
            Kind = UninstallEntryKind.Program,
            Name = $"App {index:D3}",
            Scope = UninstallScope.Machine,
            UninstallString = $@"C:\Program Files\App{index:D3}\uninstall.exe",
        }).ToList();

        var listings = UninstallerBackend.Rate(entries, new SlowProbe(), @"C:\Windows");

        Assert.Equal(entries.Select(entry => entry.Key), listings.Select(listing => listing.Entry.Key));
    }

    private sealed class EmptyRegistry : IRegistryView
    {
        public IReadOnlyList<string> SubKeyNames(string path) => [];

        public string? Value(string path, string name) => null;

        public int? DwordValue(string path, string name) => null;
    }

    /// <summary>Each reader waits until the other one has started: run in a row, the first would wait forever (here: 10 s).</summary>
    private sealed class Rendezvous
    {
        private readonly TaskCompletionSource _winget = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _store = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string?> WingetAsync()
        {
            _winget.TrySetResult();
            await _store.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return null;
        }

        public async Task<IReadOnlyList<InstalledProgramEntry>?> StoreAsync()
        {
            _store.TrySetResult();
            await _winget.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return [];
        }
    }

    private sealed class Winget(Rendezvous meet) : IWingetListSource
    {
        public Task<string?> ListAsync(CancellationToken cancellationToken) => meet.WingetAsync();
    }

    private sealed class Store(Rendezvous meet) : IAppxPackageSource
    {
        public Task<IReadOnlyList<InstalledProgramEntry>?> ReadAsync(CancellationToken cancellationToken) => meet.StoreAsync();
    }

    [Fact]
    public async Task The_inventory_reads_winget_and_the_store_packages_side_by_side_and_times_each()
    {
        var meet = new Rendezvous();
        var phases = new System.Collections.Concurrent.ConcurrentDictionary<string, long>();
        var inventory = new InstalledProgramInventory(new EmptyRegistry(), new Store(meet), new Winget(meet));

        await inventory.ReadAsync(CancellationToken.None, (name, ms) => phases[name] = ms).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["registry", "store", "winget"], phases.Keys.Order(StringComparer.Ordinal));
    }
}

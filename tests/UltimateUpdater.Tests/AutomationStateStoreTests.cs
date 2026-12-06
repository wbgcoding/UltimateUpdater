using UltimateUpdater.Services.Automation;

namespace UltimateUpdater.Tests;

public class AutomationStateStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wu-automation-state-").FullName;

    private string StatePath => Path.Combine(_dir, "automation-state.json");

    private AutomationStateStore NewStore() => new(new LoggingService(), StatePath);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Last_runs_survive_a_new_store_on_the_same_file()
    {
        var when = new DateTimeOffset(2026, 12, 7, 8, 30, 0, TimeSpan.FromHours(1));
        NewStore().SetLastRun("scan", when);
        NewStore().SetLastRun("cleanup-abc", when.AddDays(1));

        var reloaded = NewStore();
        Assert.Equal(when, reloaded.GetLastRun("scan"));
        Assert.Equal(when.AddDays(1), reloaded.GetLastRun("cleanup-abc"));
        Assert.Null(reloaded.GetLastRun("update"));
    }

    [Fact]
    public void The_rest_of_the_state_round_trips()
    {
        var store = NewStore();
        store.AddNotifiedKeys(["winget:a:1", "winget:b:2"]);
        store.RecordGuardEnforcement("HKCU|x");
        store.RecordGuardEnforcement("HKCU|x");
        var notice = DateTimeOffset.UtcNow;
        store.SetLastSkipNotice(notice);

        var reloaded = NewStore();
        Assert.Equal(["winget:a:1", "winget:b:2"], reloaded.LoadNotifiedKeys().Order().ToArray());
        Assert.Equal(2, reloaded.GetGuardEnforcements("HKCU|x"));
        Assert.Equal(notice, reloaded.Load().LastSkipNotice);
    }

    [Fact]
    public void A_broken_file_reads_as_empty_and_is_replaced_by_the_next_write()
    {
        File.WriteAllText(StatePath, "{ not json");
        var lines = new List<string>();
        var store = new AutomationStateStore(new LoggingService(line => { lock (lines) lines.Add(line); }), StatePath);

        Assert.Empty(store.Load().LastRun);
        store.SetLastRun("scan", DateTimeOffset.UtcNow);

        Assert.NotNull(store.GetLastRun("scan"));
    }

    [Fact]
    public void A_file_past_the_size_cap_reads_as_empty()
    {
        File.WriteAllText(StatePath, new string(' ', AutomationStateStore.MaxFileBytes + 10));

        var state = NewStore().Load();

        Assert.Empty(state.LastRun);
        Assert.Empty(state.NotifiedUpdateKeys);
    }

    [Fact]
    public void Explicit_nulls_in_the_file_never_reach_the_caller()
    {
        File.WriteAllText(StatePath, """{ "lastRun": null, "notifiedUpdateKeys": null, "guardEnforcements": null }""");

        var state = NewStore().Load();

        Assert.NotNull(state.LastRun);
        Assert.NotNull(state.NotifiedUpdateKeys);
        Assert.NotNull(state.GuardEnforcements);
    }

    [Fact]
    public void The_notified_keys_keep_the_newest_2000()
    {
        var store = NewStore();
        store.AddNotifiedKeys(Enumerable.Range(0, 2100).Select(i => $"src:id{i}:1"));

        var keys = store.LoadNotifiedKeys();

        Assert.Equal(AutomationStateStore.MaxNotifiedKeys, keys.Count);
        Assert.DoesNotContain("src:id99:1", keys);
        Assert.Contains("src:id100:1", keys);
        Assert.Contains("src:id2099:1", keys);
    }

    [Fact]
    public void A_key_added_again_moves_to_the_newest_end_instead_of_duplicating()
    {
        var store = NewStore();
        store.AddNotifiedKeys(["a", "b", "c"]);
        store.AddNotifiedKeys(["a"]);

        Assert.Equal(["b", "c", "a"], store.Load().NotifiedUpdateKeys);
    }

    [Fact]
    public void Guard_entries_are_capped()
    {
        var store = NewStore();
        for (var i = 0; i < 120; i++)
            store.RecordGuardEnforcement($"entry{i}");

        Assert.Equal(AutomationStateStore.MaxGuardEntries, store.Load().GuardEnforcements.Count);
    }

    [Fact]
    public void A_missing_folder_is_created_on_write()
    {
        var nested = Path.Combine(_dir, "deeper", "automation-state.json");
        var store = new AutomationStateStore(new LoggingService(), nested);

        store.SetLastRun("scan", DateTimeOffset.UtcNow);

        Assert.True(File.Exists(nested));
    }
}

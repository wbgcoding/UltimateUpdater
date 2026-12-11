using System.Globalization;
using UltimateUpdater.Services.App;

namespace UltimateUpdater.Tests;

/// <summary>"Clear history" removes the updates and keeps what the uninstaller can still undo.</summary>
[Collection("UiLanguage")]
public sealed class HistoryClearTests : IDisposable
{
    private readonly string _dir = TestTempRun.Create("wu-history-clear-");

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

    private string HistoryPath => Path.Combine(_dir, "history.jsonl");

    private HistoryService NewService() => new(new LoggingService(), HistoryPath);

    private static string QuarantineName(int daysAgo) =>
        DateTime.Now.AddDays(-daysAgo).ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture);

    private static HistoryEntry Install(string id, bool success = true) => new()
    {
        Timestamp = DateTimeOffset.Now.AddMinutes(-5),
        SourceId = "winget",
        ItemId = id,
        Name = id,
        FromVersion = "1.0",
        ToVersion = "2.0",
        Success = success,
        Error = success ? null : "failed",
    };

    private HistoryService Seeded()
    {
        var history = NewService();
        history.Append(Install("plain-ok"));
        history.Append(Install("plain-failed", success: false));
        history.Append(new HistoryEntry
        {
            Timestamp = DateTimeOffset.Now.AddMinutes(-4),
            SourceId = "winget",
            ItemId = "rolled-back",
            Name = "rolled-back",
            FromVersion = "2.0",
            ToVersion = "1.0",
            Success = true,
            IsRollback = true,
        });
        history.Append(new HistoryEntry
        {
            Timestamp = DateTimeOffset.Now.AddMinutes(-3),
            SourceId = "uninstaller",
            ItemId = "fresh-leftovers",
            Name = "fresh-leftovers",
            Action = "leftovers",
            Success = true,
            QuarantineUser = QuarantineName(1),
        });
        history.Append(new HistoryEntry
        {
            Timestamp = DateTimeOffset.Now.AddMinutes(-2),
            SourceId = "uninstaller",
            ItemId = "expired-leftovers",
            Name = "expired-leftovers",
            Action = "leftovers",
            Success = true,
            QuarantineUser = QuarantineName(30),
        });
        return history;
    }

    [Fact]
    public void Clear_keeps_undo_entries()
    {
        var history = Seeded();

        Assert.True(history.ClearUpdates());

        var left = history.Read().Select(e => e.ItemId).OrderBy(id => id, StringComparer.Ordinal).ToList();
        Assert.Equal(["fresh-leftovers", "plain-ok"], left);
    }

    [Fact]
    public void Clear_survives_a_restart()
    {
        Seeded().ClearUpdates();

        var reopened = NewService();

        Assert.Equal(2, reopened.Read().Count);
        reopened.Append(Install("after-the-clear"));
        Assert.Equal(3, NewService().Read().Count);
    }

    [Fact]
    public void Clear_also_empties_the_rotated_file_and_refreshes_the_rollback_index()
    {
        var history = Seeded();
        Assert.Contains("winget:plain-ok", history.LastSuccessfulInstallByItem().Keys);
        File.Copy(HistoryPath, HistoryPath + ".1");

        Assert.True(history.ClearUpdates());

        Assert.False(File.Exists(HistoryPath + ".1"));
        Assert.Contains("winget:plain-ok", history.LastSuccessfulInstallByItem().Keys);
        Assert.Single(history.Read(), e => e.ItemId == "plain-ok");
    }

    [Fact]
    public void Clear_keeps_the_newest_qualifying_install_per_item_so_the_downgrade_offer_survives()
    {
        var history = NewService();
        var older = Install("tool");
        older.Timestamp = DateTimeOffset.Now.AddMinutes(-30);
        older.FromVersion = "1.0";
        older.ToVersion = "2.0";
        var newer = Install("tool");
        newer.Timestamp = DateTimeOffset.Now.AddMinutes(-10);
        newer.FromVersion = "2.0";
        newer.ToVersion = "3.0";
        history.Append(older);
        history.Append(newer);
        history.Append(Install("other", success: false));

        Assert.True(history.ClearUpdates());

        var left = history.Read();
        var kept = Assert.Single(left);
        Assert.Equal("2.0", kept.FromVersion);
        Assert.Equal("2.0", history.LastSuccessfulInstallByItem()["winget:tool"].FromVersion);
    }

    [Fact]
    public void A_rollback_entry_is_cleared_like_any_other_when_nothing_else_needs_it()
    {
        var history = NewService();
        history.Append(new HistoryEntry
        {
            Timestamp = DateTimeOffset.Now.AddMinutes(-4),
            SourceId = "winget",
            ItemId = "rolled-back",
            Name = "rolled-back",
            FromVersion = "2.0",
            ToVersion = "1.0",
            Success = true,
            IsRollback = true,
        });

        Assert.True(history.ClearUpdates());

        Assert.Empty(history.Read());
    }

    [Fact]
    public void Clear_of_an_empty_or_missing_history_is_a_no_op()
    {
        Assert.True(NewService().ClearUpdates());
        Assert.False(File.Exists(HistoryPath));
    }

    [Fact]
    public void The_view_model_drops_the_rows_and_disables_the_button_once_nothing_is_left_to_clear()
    {
        var history = Seeded();
        var viewModel = new ViewModels.History.HistoryViewModel(history);
        Assert.True(viewModel.CanClearUpdates);
        Assert.Equal(5, viewModel.Entries.Count);

        viewModel.ClearUpdatesCommand.Execute(null);

        Assert.Equal(["fresh-leftovers", "plain-ok"], viewModel.Entries.Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal).ToList());
        Assert.False(viewModel.CanClearUpdates);
        Assert.False(viewModel.ClearUpdatesCommand.CanExecute(null));
        Assert.Equal(2, viewModel.Entries.Count);
        Assert.Equal(2, viewModel.EntriesView.Cast<object>().Count());
        Assert.Equal(2, viewModel.Runs.Sum(run => run.Rows.Count));
    }

    [Fact]
    public void The_view_model_has_nothing_to_clear_over_an_undo_only_history()
    {
        var history = NewService();
        history.Append(new HistoryEntry
        {
            Timestamp = DateTimeOffset.Now.AddMinutes(-1),
            SourceId = "uninstaller",
            ItemId = "fresh-leftovers",
            Name = "fresh-leftovers",
            Action = "leftovers",
            Success = true,
            QuarantineUser = QuarantineName(1),
        });

        var viewModel = new ViewModels.History.HistoryViewModel(history);

        Assert.False(viewModel.CanClearUpdates);
    }
}

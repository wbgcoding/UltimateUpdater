
namespace UltimateUpdater.Tests;

/// <summary>
/// Copying the filtered history to the clipboard as tab-separated text. Only
/// <see cref="HistoryViewModel.BuildClipboardText"/> is exercised directly, the pure part of the
/// feature; the clipboard call itself is not something a headless test can assert on.
/// </summary>
[Collection("UiLanguage")]
[Trait("Layer", "UI")]
public class HistoryViewModelTests : IDisposable
{
    private readonly string _tempDir = Directory.CreateTempSubdirectory("uu-history-vm-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static HistoryRowViewModel Row(
        string name, string? from, string? to, string sourceId, bool success = true, string? error = null) =>
        new(new HistoryEntry
        {
            Timestamp = new DateTimeOffset(2026, 1, 2, 10, 30, 0, TimeSpan.Zero),
            SourceId = sourceId,
            ItemId = name,
            Name = name,
            FromVersion = from,
            ToVersion = to,
            Success = success,
            Error = error,
        });

    private static HistoryRowViewModel Unchanged(int count) =>
        new(new HistoryEntry
        {
            Timestamp = DateTimeOffset.Now, SourceId = "winget", ItemId = "Vendor.App", Name = "App",
            FromVersion = "1.0", ToVersion = "2.0", Success = true, VersionUnchanged = true,
        }, unchangedCount: count);

    private HistoryViewModel ViewModelFor(params HistoryEntry[] entries)
    {
        var history = new HistoryService(
            new LoggingService(), Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".jsonl"));
        foreach (var entry in entries)
            history.Append(entry);

        return new HistoryViewModel(history, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "winget" }, _ => { });
    }

    private static HistoryEntry Install(string from, string to, DateTimeOffset at, bool rollback = false, bool unchanged = false) => new()
    {
        Timestamp = at, SourceId = "winget", ItemId = "Vendor.App", Name = "App",
        FromVersion = from, ToVersion = to, Success = true, IsRollback = rollback, VersionUnchanged = unchanged,
    };

    private static HistoryEntry Removed(string? wingetId, bool success = true, string action = "uninstall") => new()
    {
        Timestamp = DateTimeOffset.Now, SourceId = "uninstaller", ItemId = "k", Name = "Foo",
        Success = success, Action = action, WingetId = wingetId,
    };

    [Fact]
    public void Reinstall_is_offered_only_for_a_successful_uninstall_with_a_winget_id()
    {
        Task Reinstall(HistoryEntry entry) => Task.CompletedTask;

        Assert.True(new HistoryRowViewModel(Removed("Vendor.Foo"), onReinstall: Reinstall).CanReinstall);
        Assert.False(new HistoryRowViewModel(Removed(null), onReinstall: Reinstall).CanReinstall);
        Assert.False(new HistoryRowViewModel(Removed(""), onReinstall: Reinstall).CanReinstall);
        Assert.False(new HistoryRowViewModel(Removed("Vendor.Foo", success: false), onReinstall: Reinstall).CanReinstall);
        Assert.False(new HistoryRowViewModel(Removed("Vendor.Foo", action: "install"), onReinstall: Reinstall).CanReinstall);
        Assert.False(new HistoryRowViewModel(Removed("Vendor.Foo", action: "leftovers"), onReinstall: Reinstall).CanReinstall);
        // Without a handler nothing is offered, so a window that cannot reinstall shows no dead button.
        Assert.False(new HistoryRowViewModel(Removed("Vendor.Foo")).CanReinstall);
    }

    [Fact]
    public void The_reinstall_command_hands_the_entry_to_the_handler()
    {
        HistoryEntry? received = null;
        var entry = Removed("Vendor.Foo");
        var row = new HistoryRowViewModel(entry, onReinstall: e =>
        {
            received = e;
            return Task.CompletedTask;
        });

        row.ReinstallCommand.Execute(null);

        Assert.Same(entry, received);
    }

    [Fact]
    public void The_copied_note_is_gone_once_the_list_changes()
    {
        var at = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
        var viewModel = ViewModelFor(Install("1.0", "2.0", at), Install("2.0", "3.0", at.AddHours(1)));
        viewModel.SetClipboardText = _ => { };

        viewModel.CopyListCommand.Execute(null);
        Assert.True(viewModel.HasCopiedMessage);

        viewModel.SearchQuery = "zzz-no-such-package";

        Assert.Equal(string.Empty, viewModel.CopiedMessage);
    }

    [Fact]
    public void A_copy_that_fails_on_a_held_clipboard_says_so_instead_of_keeping_the_earlier_success()
    {
        LocalizationService.Instance.Apply("en");
        var viewModel = ViewModelFor(Install("1.0", "2.0", new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero)));
        viewModel.SetClipboardText = _ => { };
        viewModel.CopyListCommand.Execute(null);

        viewModel.SetClipboardText = _ => throw new System.Runtime.InteropServices.ExternalException("clipboard held");
        viewModel.CopyListCommand.Execute(null);

        Assert.Equal(LocalizationService.Instance["HistoryCopyFailed"], viewModel.CopiedMessage);
    }

    [Fact]
    public void A_rollback_entry_is_not_offered_as_a_point_to_downgrade_from()
    {
        var older = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
        var viewModel = ViewModelFor(
            Install("1.0", "2.0", older),
            Install("2.0", "1.0", older.AddHours(1), rollback: true));

        // Newest first: the rollback itself is no point to go back from; the install before it still is, as in the rollback index.
        Assert.False(viewModel.Entries[0].CanDowngrade);
        Assert.True(viewModel.Entries[1].CanDowngrade);
    }

    [Fact]
    public void An_install_that_left_the_version_unchanged_is_not_offered_as_a_downgrade()
    {
        var viewModel = ViewModelFor(Install("1.0", "1.0", new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero), unchanged: true));

        Assert.DoesNotContain(viewModel.Entries, r => r.CanDowngrade);
    }

    [Fact]
    public void An_ordinary_newest_install_from_a_pinning_source_still_offers_the_downgrade()
    {
        var viewModel = ViewModelFor(Install("1.0", "2.0", new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero)));

        Assert.Single(viewModel.Entries, r => r.CanDowngrade);
    }

    [Fact]
    public void An_unchanged_install_explains_itself_and_names_the_repeat_count_from_the_second_time()
    {
        var first = Unchanged(1).ResultTooltip;
        var third = Unchanged(3).ResultTooltip;

        Assert.False(string.IsNullOrWhiteSpace(first));
        Assert.DoesNotContain('\n', first!);
        Assert.StartsWith(first!, third);
        Assert.Contains("3", third!);
        Assert.Contains('\n', third!);
    }

    [Fact]
    public void A_failed_entry_keeps_its_error_as_the_result_tooltip()
    {
        Assert.Equal("boom", Row("App", "1.0", "2.0", "winget", success: false, error: "boom").ResultTooltip);
        Assert.Null(Row("App", "1.0", "2.0", "winget").ResultTooltip);
    }

    [Fact]
    public void The_header_line_names_every_column_in_order()
    {
        var text = HistoryViewModel.BuildClipboardText([]);
        var header = text.Split("\r\n")[0].Split('\t');

        Assert.Equal(6, header.Length);
        Assert.All(header, cell => Assert.False(string.IsNullOrWhiteSpace(cell)));
    }

    [Fact]
    public void An_empty_selection_yields_only_the_header()
    {
        var text = HistoryViewModel.BuildClipboardText([]);

        Assert.Single(text.Split("\r\n"));
    }

    [Fact]
    public void Each_row_becomes_one_tab_separated_line_with_its_own_cells()
    {
        var rows = new[]
        {
            Row("7-Zip", "23.0", "23.1", "winget"),
            Row("Notepad++", null, "8.6", "winget", success: false, error: "failed"),
        };

        var lines = HistoryViewModel.BuildClipboardText(rows).Split("\r\n");

        Assert.Equal(3, lines.Length); // header plus two rows
        var first = lines[1].Split('\t');
        Assert.Equal("7-Zip", first[0]);
        Assert.Equal("23.0", first[1]);
        Assert.Equal("23.1", first[2]);

        var second = lines[2].Split('\t');
        Assert.Equal("Notepad++", second[0]);
        Assert.Equal("-", second[1]); // no from version: the row's own hyphen placeholder, never blank
        Assert.Equal("8.6", second[2]);
    }

    /// <summary>An uninstaller entry carries a registry display name any installer wrote: a formula start is defused and tabs and line breaks are flattened, so a paste into a spreadsheet runs nothing and keeps its columns.</summary>
    [Fact]
    public void A_name_that_looks_like_a_formula_is_defused_and_tabs_and_line_breaks_are_flattened()
    {
        var rows = new[]
        {
            Row("=1+1\tx", "-", "@SUM(1)", "winget"),
            Row("Two\r\nlines", "1.0", "2.0", "winget"),
        };

        var lines = HistoryViewModel.BuildClipboardText(rows).Split("\r\n");

        Assert.Equal(3, lines.Length);
        var first = lines[1].Split('\t');
        Assert.Equal("'=1+1 x", first[0]);
        Assert.Equal("-", first[1]);
        Assert.Equal("'@SUM(1)", first[2]);
        Assert.Equal(lines[0].Split('\t').Length, first.Length);
        Assert.Equal("Two  lines", lines[2].Split('\t')[0]);
    }

    /// <summary>A row the user stopped is neither a success nor a failure: it reads as cancelled, takes the
    /// caution styling and stays out of the "show only failed" filter.</summary>
    [Fact]
    public void A_cancelled_entry_reads_as_cancelled_and_not_as_a_failure()
    {
        var row = new HistoryRowViewModel(new HistoryEntry
        {
            Timestamp = new DateTimeOffset(2026, 1, 2, 10, 30, 0, TimeSpan.Zero),
            SourceId = "winget",
            ItemId = "git",
            Name = "git",
            Success = false,
            IsCancelled = true,
        });

        Assert.Equal(LocalizationService.Instance["RowCancelled"], row.Result);
        Assert.False(row.Failed);
        Assert.False(row.Succeeded);
        Assert.True(row.IsManualHandoff);
    }

    private static HistoryRowViewModel SuccessRow(string action = "install", bool isRollback = false) =>
        new(new HistoryEntry
        {
            Timestamp = new DateTimeOffset(2026, 1, 2, 10, 30, 0, TimeSpan.Zero),
            SourceId = "winget",
            ItemId = "git",
            Name = "git",
            Success = true,
            Action = action,
            IsRollback = isRollback,
        });

    /// <summary>A successful entry says what was done: updated, rolled back or uninstalled.</summary>
    [Fact]
    public void A_successful_entry_reads_as_updated_rolled_back_or_uninstalled()
    {
        var language = LocalizationService.Instance.CurrentLanguage;
        LocalizationService.Instance.Apply("en");
        try
        {
            Assert.Equal("Updated", SuccessRow().Result);
            Assert.Equal("Rolled back", SuccessRow(isRollback: true).Result);
            Assert.Equal("Uninstalled", SuccessRow(action: "uninstall").Result);
            Assert.False(SuccessRow(action: "uninstall").Failed);
            Assert.False(Row("x", null, null, "winget", success: false).Succeeded);
            Assert.True(SuccessRow().Succeeded);
            Assert.True(SuccessRow(isRollback: true).Succeeded);
            Assert.True(SuccessRow(action: "uninstall").Succeeded);
        }
        finally
        {
            LocalizationService.Instance.Apply(language);
        }
    }

    [Fact]
    public async Task CreateAsync_loads_the_same_entries_the_synchronous_constructor_does()
    {
        var path = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".jsonl");
        var history = new HistoryService(new LoggingService(), path);
        foreach (var name in new[] { "a", "b" })
        {
            history.Append(new HistoryEntry
            {
                Timestamp = DateTimeOffset.UtcNow,
                SourceId = "winget", ItemId = name, Name = name,
                FromVersion = "1.0", ToVersion = "2.0", Success = true,
            });
        }

        var viewModel = await HistoryViewModel.CreateAsync(history);

        Assert.Equal(2, viewModel.Entries.Count);
        Assert.Equal(new HistoryViewModel(history).Entries.Select(e => e.Name), viewModel.Entries.Select(e => e.Name));
    }

    [Fact]
    public void A_new_view_model_without_saved_table_state_restores_a_collapsed_column_width()
    {
        WpfHarness.OnUiThread(() =>
        {
            var resources = System.Windows.Application.Current!.Resources;
            var history = new HistoryService(
                new LoggingService(), Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".jsonl"));
            try
            {
                // A column hidden earlier leaves its app-wide width at 0; a full reset deletes the saved
                // state, so the next window must put the width back instead of inheriting the 0.
                resources["HistoryColWidthSource"] = new System.Windows.GridLength(0);

                var viewModel = new HistoryViewModel(history);

                Assert.False(viewModel.IsColumnHidden("source"));
                Assert.Equal(110, ((System.Windows.GridLength)resources["HistoryColWidthSource"]).Value);
            }
            finally
            {
                resources["HistoryColWidthSource"] = new System.Windows.GridLength(110);
            }
        });
    }

    [Fact]
    public void A_language_change_re_raises_the_date_size_and_automation_texts_of_a_history_row()
    {
        var row = Row("App", "1.0", "2.0", "winget");
        var raised = new List<string>();
        row.PropertyChanged += (_, e) => raised.Add(e.PropertyName!);

        row.RefreshLocalizedText();

        Assert.Contains(nameof(HistoryRowViewModel.When), raised);
        Assert.Contains(nameof(HistoryRowViewModel.SizeText), raised);
        Assert.Contains(nameof(HistoryRowViewModel.AutomationName), raised);
    }

    [Fact]
    public void A_language_change_re_raises_the_freed_size_of_a_cleanup_history_area()
    {
        var area = new CleanupHistoryAreaViewModel(new UltimateUpdater.Services.Cleanup.CleanupHistoryArea { Id = "temp", TitleKey = "CleanupHistoryFreed", FreedBytes = 1536 });
        var raised = new List<string>();
        area.PropertyChanged += (_, e) => raised.Add(e.PropertyName!);

        area.RefreshLocalizedText();

        Assert.Contains(nameof(CleanupHistoryAreaViewModel.FreedText), raised);
    }
}

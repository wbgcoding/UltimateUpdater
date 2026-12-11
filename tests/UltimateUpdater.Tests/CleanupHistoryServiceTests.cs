using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>Deleting history, one entry or all of them, has to actually rewrite the
/// file on disk, not just clear whatever is in memory. Real temp files, no mocking, same reasoning as
/// every other test in this suite that touches actual persistence.</summary>
public class CleanupHistoryServiceTests : IDisposable
{
    private readonly List<string> _folders = [];

    private string TempHistoryPath()
    {
        var folder = Directory.CreateTempSubdirectory("wu-cleanup-history-").FullName;
        _folders.Add(folder);
        return Path.Combine(folder, "history.json");
    }

    public void Dispose()
    {
        foreach (var folder in _folders)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // a leftover temp folder is harmless
            }
        }
    }

    private static CleanupHistoryEntry Entry(DateTimeOffset timestamp, long freedBytes = 100) => new()
    {
        Timestamp = timestamp,
        FreedBytes = freedBytes,
        Areas = [],
    };

    [Fact]
    public void Load_on_a_file_that_does_not_exist_yet_returns_an_empty_list()
    {
        var service = new CleanupHistoryService(new LoggingService(), TempHistoryPath());

        Assert.Empty(service.Load());
    }

    [Fact]
    public void A_null_element_and_a_null_area_list_do_not_break_load_or_append()
    {
        var path = TempHistoryPath();
        File.WriteAllText(path, "[null, {\"timestamp\":\"2026-01-01T00:00:00+00:00\",\"areas\":null}]");
        var service = new CleanupHistoryService(new LoggingService(), path);

        var loaded = service.Load();

        Assert.Single(loaded);
        Assert.Empty(loaded[0].Areas);
        service.Append(Entry(DateTimeOffset.UtcNow));
        Assert.Equal(2, service.Load().Count);
    }

    [Fact]
    public void Append_writes_the_entry_to_disk_and_a_fresh_read_sees_it()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        var timestamp = DateTimeOffset.UtcNow;

        service.Append(Entry(timestamp, 42));

        Assert.True(File.Exists(path));
        var reloaded = new CleanupHistoryService(new LoggingService(), path).Load();
        Assert.Single(reloaded);
        Assert.Equal(timestamp, reloaded[0].Timestamp);
        Assert.Equal(42, reloaded[0].FreedBytes);
    }

    /// <summary>Same temp-file-then-move contract as SettingsService/HistoryService: a crash or an AV
    /// lock mid-write must never truncate the only record of what a cleanup removed, so the write must
    /// never touch the real file in place.</summary>
    [Fact]
    public void Append_leaves_no_tmp_file_behind_and_writes_exactly_the_expected_content()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        var timestamp = DateTimeOffset.UtcNow;

        service.Append(Entry(timestamp, 99));

        Assert.False(File.Exists(path + ".tmp"));
        var reloaded = service.Load();
        Assert.Single(reloaded);
        Assert.Equal(99, reloaded[0].FreedBytes);
    }

    [Fact]
    public void Append_puts_the_newest_entry_first()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        var older = DateTimeOffset.UtcNow.AddDays(-2);
        var newer = DateTimeOffset.UtcNow;

        service.Append(Entry(older));
        service.Append(Entry(newer));

        var loaded = service.Load();
        Assert.Equal(newer, loaded[0].Timestamp);
        Assert.Equal(older, loaded[1].Timestamp);
    }

    /// <summary>A history file that no longer parses must not simply be overwritten by the next run's
    /// entry: every earlier run would be gone for good. It is kept aside, and the new run still lands.</summary>
    [Fact]
    public void Append_over_a_corrupt_file_keeps_the_old_file_aside()
    {
        var path = TempHistoryPath();
        const string corrupt = "[{\"timestamp\": \"2026-01-01T00:00:00+00:00\", \"freedBytes\": 1";
        File.WriteAllText(path, corrupt);
        var service = new CleanupHistoryService(new LoggingService(), path);
        var timestamp = DateTimeOffset.UtcNow;

        service.Append(Entry(timestamp, 7));

        var reloaded = new CleanupHistoryService(new LoggingService(), path).Load();
        Assert.Equal(timestamp, Assert.Single(reloaded).Timestamp);
        var aside = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "history.corrupt*.json"));
        Assert.Equal(corrupt, File.ReadAllText(aside));
    }

    /// <summary>Two unreadable files in a row (even within one second) both let the new run land, and only one
    /// copy is kept aside.</summary>
    [Fact]
    public void Two_corrupt_loads_in_a_row_keep_one_copy_and_lose_no_entry()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);

        File.WriteAllText(path, "[{\"timestamp\": 1");
        var first = DateTimeOffset.UtcNow;
        service.Append(Entry(first, 1));

        File.WriteAllText(path, "[{\"timestamp\": 2");
        var second = first.AddMinutes(1);
        service.Append(Entry(second, 2));

        var reloaded = new CleanupHistoryService(new LoggingService(), path).Load();
        Assert.Equal(second, Assert.Single(reloaded).Timestamp);
        var aside = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "history.corrupt*.json"));
        Assert.Equal("[{\"timestamp\": 2", File.ReadAllText(aside));
    }

    /// <summary>The service-layer half of the deletion contract: the file on disk actually changes.</summary>
    [Fact]
    public void Remove_deletes_only_the_matching_entry_and_the_file_on_disk_reflects_it()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        var keep = DateTimeOffset.UtcNow.AddDays(-1);
        var drop = DateTimeOffset.UtcNow;

        service.Append(Entry(keep));
        service.Append(Entry(drop));

        service.Remove(drop);

        var reloaded = new CleanupHistoryService(new LoggingService(), path).Load();
        Assert.Single(reloaded);
        Assert.Equal(keep, reloaded[0].Timestamp);
    }

    [Fact]
    public void Remove_with_an_unknown_timestamp_does_nothing_and_does_not_throw()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        service.Append(Entry(DateTimeOffset.UtcNow));

        service.Remove(DateTimeOffset.UtcNow.AddYears(-1));

        Assert.Single(service.Load());
    }

    /// <summary>The empty state has to be reachable: the file genuinely stops holding anything rather
    /// than becoming an empty-but-present JSON array forever.</summary>
    [Fact]
    public void Clear_removes_the_file_so_a_fresh_read_is_empty()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        service.Append(Entry(DateTimeOffset.UtcNow));
        Assert.True(File.Exists(path));

        service.Clear();

        Assert.False(File.Exists(path));
        Assert.Empty(new CleanupHistoryService(new LoggingService(), path).Load());
    }

    /// <summary>A defragmentation area's title carries a formatting argument (the drive display
    /// name), and it must round-trip through a real save/load, not just survive in memory.</summary>
    [Fact]
    public void A_defrag_area_with_a_title_argument_round_trips_through_disk()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        var entry = new CleanupHistoryEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            FreedBytes = 0,
            Areas =
            [
                new CleanupHistoryArea
                {
                    Id = "defrag-e",
                    TitleKey = "CleanupDefragRowHdd",
                    TitleArguments = ["Games E:\\"],
                },
            ],
        };

        service.Append(entry);

        var reloaded = new CleanupHistoryService(new LoggingService(), path).Load();
        var area = Assert.Single(Assert.Single(reloaded).Areas);
        Assert.Equal(["Games E:\\"], area.TitleArguments);
    }

    [Fact]
    public void A_not_done_area_keeps_its_reason_across_a_reload()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        service.Append(new CleanupHistoryEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Areas =
            [
                new CleanupHistoryArea
                {
                    Id = "system-repair-dism", TitleKey = "CleanupDefragRowHdd", NotDone = true,
                    NoteKey = "CleanupToolFailed", NoteArguments = ["0x800F0806"],
                },
            ],
        });

        var area = Assert.Single(Assert.Single(new CleanupHistoryService(new LoggingService(), path).Load()).Areas);
        Assert.True(area.NotDone);
        Assert.Equal("CleanupToolFailed", area.NoteKey);
        Assert.Equal(["0x800F0806"], area.NoteArguments);
    }

    /// <summary>An area written before this field existed (or any ordinary, statically-titled area) must
    /// still load as an empty list, never null or a crash.</summary>
    [Fact]
    public void An_area_with_no_title_arguments_loads_as_an_empty_list()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        service.Append(new CleanupHistoryEntry
        {
            Timestamp = DateTimeOffset.UtcNow,
            Areas = [new CleanupHistoryArea { Id = "user-temp", TitleKey = "CleanupUserTempName" }],
        });

        var reloaded = new CleanupHistoryService(new LoggingService(), path).Load();
        Assert.All(reloaded.SelectMany(e => e.Areas), area => Assert.Empty(area.TitleArguments));
    }

    /// <summary>A file past the cap is read as corrupt even when its content would parse: it is kept aside
    /// and a new history starts, instead of the whole file being pulled into memory.</summary>
    [Fact]
    public void An_oversized_history_file_is_kept_aside_and_a_new_history_started()
    {
        var path = TempHistoryPath();
        var directory = Path.GetDirectoryName(path)!;
        File.WriteAllText(path, "[" + new string(' ', (int)CleanupHistoryService.MaxFileBytes + 1000) + "]");
        var service = new CleanupHistoryService(new LoggingService(), path);

        Assert.Empty(service.Load());

        service.Append(Entry(DateTimeOffset.UtcNow, 7));

        Assert.Single(Directory.GetFiles(directory, "*.corrupt*.json"));
        Assert.Single(service.Load());
    }

    [Fact]
    public void Duration_round_trips()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        var entry = Entry(DateTimeOffset.UtcNow);
        entry.Areas =
        [
            new CleanupHistoryArea { Id = "temp", TitleKey = "x", DurationMs = 12_345 },
            new CleanupHistoryArea { Id = "skipped", TitleKey = "x", NotDone = true },
        ];

        service.Append(entry);

        var areas = new CleanupHistoryService(new LoggingService(), path).Load().Single().Areas;
        Assert.Equal(12_345, areas[0].DurationMs);
        Assert.Null(areas[1].DurationMs);
    }

    private static CleanupHistoryArea AreaWithFolders(int folders, int pathLength = 20) => new()
    {
        Id = "user-temp",
        TitleKey = "x",
        TopRemovedFolders = Enumerable.Range(1, folders)
            .Select(i => new CleanupHistoryFolder("C:/data/" + new string('f', pathLength) + i, i * 1000L))
            .ToList(),
    };

    [Fact]
    public void Top_folders_round_trip_and_are_capped_at_20()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        var entry = Entry(DateTimeOffset.UtcNow);
        entry.Areas = [new CleanupHistoryArea
        {
            Id = "user-temp",
            TitleKey = "x",
            TopRemovedFolders = CleanupHistoryFolder.Top(Enumerable.Range(1, 35)
                .Select(i => new CleanupHistoryFolder("C:/cache/folder" + i, i * 100L))),
        }];

        service.Append(entry);

        var loaded = new CleanupHistoryService(new LoggingService(), path).Load().Single().Areas.Single().TopRemovedFolders;
        Assert.Equal(20, loaded.Count);
        Assert.Equal(new CleanupHistoryFolder("C:/cache/folder35", 3500), loaded[0]);
        Assert.Equal(new CleanupHistoryFolder("C:/cache/folder16", 1600), loaded[^1]);
        Assert.Equal(loaded.OrderByDescending(f => f.Bytes).ToList(), loaded);
    }

    [Fact]
    public void Folders_that_freed_nothing_are_not_kept()
    {
        var top = CleanupHistoryFolder.Top([new("C:/a", 0), new("", 50), new("C:/b", 5)]);

        Assert.Equal([new CleanupHistoryFolder("C:/b", 5)], top);
    }

    [Fact]
    public void An_entry_written_before_the_folder_lists_existed_loads_with_an_empty_list()
    {
        var path = TempHistoryPath();
        File.WriteAllText(path, """[{"timestamp":"2026-01-01T00:00:00+00:00","areas":[{"id":"a","titleKey":"x","freedBytes":5}]}]""");

        var area = new CleanupHistoryService(new LoggingService(), path).Load().Single().Areas.Single();

        Assert.Empty(area.TopRemovedFolders);
    }

    [Fact]
    public void Oversize_history_drops_folder_lists_of_old_entries_first()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        var baseTime = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

        // Each entry carries 20 folders of 2 000 characters: roughly 40 KB, so 40 of them pass the 1 MiB limit.
        for (var run = 0; run < 40; run++)
        {
            var entry = Entry(baseTime.AddDays(run));
            entry.Areas = [AreaWithFolders(20, pathLength: 2000)];
            service.Append(entry);
        }

        Assert.True(new FileInfo(path).Length <= CleanupHistoryService.MaxFileBytes);
        var loaded = new CleanupHistoryService(new LoggingService(), path).Load();
        Assert.Equal(40, loaded.Count);

        // Newest first: the newest keep their lists, the oldest lost theirs, and the lists vanish in age order.
        var kept = loaded.Select(e => e.Areas.Single().TopRemovedFolders.Count > 0).ToList();
        Assert.True(kept[0]);
        Assert.False(kept[^1]);
        var firstDropped = kept.IndexOf(false);
        Assert.All(kept.Skip(firstDropped), k => Assert.False(k));
        Assert.All(kept.Take(firstDropped), k => Assert.True(k));

        // What is dropped is only the list: the area itself stays.
        Assert.Equal("user-temp", loaded[^1].Areas.Single().Id);
    }

    [Fact]
    public void A_backup_reference_survives_a_save_and_a_load_and_is_absent_for_old_files()
    {
        var path = TempHistoryPath();
        var service = new CleanupHistoryService(new LoggingService(), path);
        var entry = Entry(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
        entry.Areas =
        [
            new CleanupHistoryArea { Id = "registry-orphaned-uninstall", TitleKey = "x", BackupReference = "ultimate updater registry backup 01.03.2026.reg" },
            new CleanupHistoryArea { Id = "temp-files", TitleKey = "y" },
        ];
        service.Append(entry);

        var loaded = new CleanupHistoryService(new LoggingService(), path).Load().Single().Areas;
        Assert.Equal("ultimate updater registry backup 01.03.2026.reg", loaded[0].BackupReference);
        Assert.Null(loaded[1].BackupReference);

        File.WriteAllText(path, """[{"timestamp":"2026-01-01T00:00:00+00:00","areas":[{"id":"a","titleKey":"x","freedBytes":5}]}]""");
        Assert.Null(new CleanupHistoryService(new LoggingService(), path).Load().Single().Areas.Single().BackupReference);
    }
}

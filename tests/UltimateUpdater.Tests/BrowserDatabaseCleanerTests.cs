using System.IO;
using Microsoft.Data.Sqlite;
using UltimateUpdater.Services;
using UltimateUpdater.Services.Cleanup;

namespace UltimateUpdater.Tests;

/// <summary>A small Chromium <c>History</c> database with the tables the cleanup knows, for tests.</summary>
internal static class FakeChromiumHistory
{
    public static void Create(string path, int urls, int downloads)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = Open(path, SqliteOpenMode.ReadWriteCreate);
        foreach (var sql in new[]
        {
            "CREATE TABLE urls (id INTEGER PRIMARY KEY, url TEXT, title TEXT)",
            "CREATE TABLE visits (id INTEGER PRIMARY KEY, url INTEGER, visit_time INTEGER)",
            "CREATE TABLE keyword_search_terms (keyword_id INTEGER, url_id INTEGER, term TEXT)",
            "CREATE TABLE downloads (id INTEGER PRIMARY KEY, target_path TEXT)",
            "CREATE TABLE downloads_url_chains (id INTEGER, chain_index INTEGER, url TEXT)",
            "CREATE TABLE meta (key TEXT, value TEXT)",
            "INSERT INTO meta VALUES ('version', '70')",
        })
        {
            Run(connection, sql);
        }

        using var transaction = connection.BeginTransaction();
        for (var i = 1; i <= urls; i++)
        {
            Run(connection, $"INSERT INTO urls VALUES ({i}, 'https://example.test/{i}', '{new string('t', 200)}')", transaction);
            Run(connection, $"INSERT INTO visits VALUES ({i}, {i}, {i})", transaction);
            Run(connection, $"INSERT INTO keyword_search_terms VALUES (1, {i}, 'term {i}')", transaction);
        }

        for (var i = 1; i <= downloads; i++)
        {
            Run(connection, $"INSERT INTO downloads VALUES ({i}, 'C:\\\\x\\\\{i}.zip')", transaction);
            Run(connection, $"INSERT INTO downloads_url_chains VALUES ({i}, 0, 'https://example.test/{i}.zip')", transaction);
        }

        transaction.Commit();
    }

    public static long Count(string path, string table)
    {
        using var connection = Open(path, SqliteOpenMode.ReadOnly);
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return (long)command.ExecuteScalar()!;
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    private static void Run(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        command.ExecuteNonQuery();
    }
}

/// <summary>The database cleanup of browser history and downloads: what it removes, what it keeps, that a
/// failure puts the database back, and that no backup copy is left behind.</summary>
[Trait("Layer", "Integration")]
public sealed class BrowserDatabaseCleanerTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "uu-dbclean-" + Guid.NewGuid().ToString("N"));
    private string History => Path.Combine(_folder, "History");

    public BrowserDatabaseCleanerTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void The_download_cleanup_removes_only_the_downloads()
    {
        FakeChromiumHistory.Create(History, urls: 50, downloads: 4);

        var result = BrowserDatabaseCleaner.Clean(History, BrowserDatabaseOperation.ChromiumDownloads);

        Assert.Equal(BrowserDatabaseStatus.Cleaned, result.Status);
        Assert.Equal(0, FakeChromiumHistory.Count(History, "downloads"));
        Assert.Equal(0, FakeChromiumHistory.Count(History, "downloads_url_chains"));
        Assert.Equal(50, FakeChromiumHistory.Count(History, "urls"));
        Assert.Equal(50, FakeChromiumHistory.Count(History, "visits"));
        Assert.False(File.Exists(History + BrowserDatabaseCleaner.BackupSuffix));
    }

    [Fact]
    public void The_history_cleanup_keeps_the_downloads_and_the_meta_table()
    {
        FakeChromiumHistory.Create(History, urls: 500, downloads: 4);
        var before = new FileInfo(History).Length;

        var result = BrowserDatabaseCleaner.Clean(History, BrowserDatabaseOperation.ChromiumHistory);

        Assert.Equal(BrowserDatabaseStatus.Cleaned, result.Status);
        Assert.Equal(0, FakeChromiumHistory.Count(History, "urls"));
        Assert.Equal(0, FakeChromiumHistory.Count(History, "visits"));
        Assert.Equal(0, FakeChromiumHistory.Count(History, "keyword_search_terms"));
        Assert.Equal(4, FakeChromiumHistory.Count(History, "downloads"));
        Assert.Equal(1, FakeChromiumHistory.Count(History, "meta"));
        Assert.True(result.FreedBytes > 0 && new FileInfo(History).Length < before);
        Assert.False(File.Exists(History + BrowserDatabaseCleaner.BackupSuffix));
    }

    [Fact]
    public void An_error_after_the_delete_restores_the_database_and_removes_the_backup()
    {
        FakeChromiumHistory.Create(History, urls: 50, downloads: 4);

        var result = BrowserDatabaseCleaner.Clean(
            History, BrowserDatabaseOperation.ChromiumHistory, afterModified: () => throw new InvalidOperationException("boom"));

        Assert.Equal(BrowserDatabaseStatus.Failed, result.Status);
        Assert.False(result.BackupKept);
        Assert.Equal(50, FakeChromiumHistory.Count(History, "urls"));
        Assert.Equal(50, FakeChromiumHistory.Count(History, "visits"));
        Assert.Equal(4, FakeChromiumHistory.Count(History, "downloads"));
        Assert.False(File.Exists(History + BrowserDatabaseCleaner.BackupSuffix));
    }

    [Fact]
    public void A_file_that_is_no_database_is_left_untouched()
    {
        File.WriteAllText(History, "not a database at all");

        var result = BrowserDatabaseCleaner.Clean(History, BrowserDatabaseOperation.ChromiumHistory);

        Assert.Equal(BrowserDatabaseStatus.Failed, result.Status);
        Assert.Equal("not a database at all", File.ReadAllText(History));
        Assert.False(File.Exists(History + BrowserDatabaseCleaner.BackupSuffix));
    }

    [Fact]
    public void A_database_without_the_expected_tables_is_not_recognised_and_not_changed()
    {
        using (var connection = new SqliteConnection($"Data Source={History};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE other (a INTEGER); INSERT INTO other VALUES (1)";
            command.ExecuteNonQuery();
        }

        var result = BrowserDatabaseCleaner.Clean(History, BrowserDatabaseOperation.ChromiumHistory);

        Assert.Equal(BrowserDatabaseStatus.NotRecognised, result.Status);
        Assert.Equal(1, FakeChromiumHistory.Count(History, "other"));
    }

    [Fact]
    public void The_measure_matches_what_a_history_cleanup_has_to_gain()
    {
        FakeChromiumHistory.Create(History, urls: 500, downloads: 2);

        var estimate = BrowserDatabaseCleaner.Measure(History, BrowserDatabaseOperation.ChromiumHistory);
        var downloads = BrowserDatabaseCleaner.Measure(History, BrowserDatabaseOperation.ChromiumDownloads);

        Assert.True(estimate > 0, "the dbstat figure is available in the bundled SQLite");
        Assert.True(estimate > downloads);
    }

    [Fact]
    public void The_database_gate_names_only_the_history_file_and_never_lets_places_sqlite_be_deleted()
    {
        var local = Path.Combine(_folder, "Local");
        var roots = new BrowserRoots(local, Path.Combine(_folder, "Roaming"));
        var profile = Path.Combine(local, "Edge", "Default");
        Directory.CreateDirectory(profile);
        var firefox = Path.Combine(roots.AppData, "Firefox", "p.default");
        Directory.CreateDirectory(firefox);

        Assert.True(BrowserDataSafety.IsAllowedDatabase(
            Path.Combine(profile, "History"), BrowserDataKind.History, profile, BrowserFamily.Chromium, roots));
        Assert.True(BrowserDataSafety.IsAllowedDatabase(
            Path.Combine(profile, "History"), BrowserDataKind.Downloads, profile, BrowserFamily.Chromium, roots));
        Assert.False(BrowserDataSafety.IsAllowedDatabase(
            Path.Combine(profile, "Login Data"), BrowserDataKind.History, profile, BrowserFamily.Chromium, roots));
        Assert.False(BrowserDataSafety.IsAllowedDatabase(
            Path.Combine(profile, "History"), BrowserDataKind.Cookies, profile, BrowserFamily.Chromium, roots));
        Assert.True(BrowserDataSafety.IsAllowedDatabase(
            Path.Combine(firefox, "places.sqlite"), BrowserDataKind.Downloads, firefox, BrowserFamily.Firefox, roots));
        Assert.False(BrowserDataSafety.IsAllowedDatabase(
            Path.Combine(firefox, "places.sqlite"), BrowserDataKind.History, firefox, BrowserFamily.Firefox, roots));
        foreach (var kind in Enum.GetValues<BrowserDataKind>())
        {
            Assert.False(BrowserDataSafety.IsAllowed(
                Path.Combine(firefox, "places.sqlite"), kind, firefox, BrowserFamily.Firefox, roots), kind.ToString());
            Assert.False(BrowserDataSafety.IsAllowed(
                Path.Combine(profile, "History"), kind, profile, BrowserFamily.Chromium, roots), kind.ToString());
        }
    }

    [Fact]
    public void An_old_cache_tick_carries_over_to_the_split_off_website_cache()
    {
        var edge = new InstalledBrowser("edge", "Microsoft Edge", BrowserFamily.Chromium, ["msedge"], []);
        var website = CleanupCatalog.BrowserTargets([edge]).Single(t => t.Browser!.Kind == BrowserDataKind.WebsiteCache);
        var selection = new Dictionary<string, bool> { ["browser:edge:cache"] = true };

        Assert.True(CleanupProfileRules.TryGetTick(selection, website, out var ticked));
        Assert.True(ticked);

        selection["browser:edge:websitecache"] = false;
        Assert.True(CleanupProfileRules.TryGetTick(selection, website, out ticked));
        Assert.False(ticked);
    }
}

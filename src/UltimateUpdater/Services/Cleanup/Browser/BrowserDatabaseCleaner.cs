using System.IO;
using Microsoft.Data.Sqlite;

namespace UltimateUpdater.Services.Cleanup;

/// <summary>What became of one database cleanup.</summary>
public enum BrowserDatabaseStatus
{
    /// <summary>Rows were removed and the change is final.</summary>
    Cleaned,

    /// <summary>The database holds nothing of the kind: it was not changed.</summary>
    NothingToRemove,

    /// <summary>The file is no database of the expected shape (missing tables, not SQLite): it was not changed.</summary>
    NotRecognised,

    /// <summary>An error stopped the run; the database is back in its earlier state (see
    /// <see cref="BrowserDatabaseResult.BackupKept"/> when even that failed).</summary>
    Failed,
}

/// <summary>The outcome of <see cref="BrowserDatabaseCleaner.Clean"/>. <paramref name="BackupKept"/> is true only
/// when the restore itself failed and the copy beside the database is the user's only intact one.</summary>
public sealed record BrowserDatabaseResult(
    BrowserDatabaseStatus Status, long FreedBytes, string? Detail = null, bool BackupKept = false);

/// <summary>
/// Removes one kind of data from a browser's SQLite database without deleting the file: Chromium's visited pages
/// (downloads stay) or its downloads, and the annotations behind Firefox's download list. The statements are fixed
/// lists over known table names, run only for tables that exist; no name, path or value read from the file is ever
/// put into SQL. Callers must have checked that the browser is closed and that the path passed
/// <see cref="BrowserDataSafety.IsAllowedDatabase"/>.
/// <para>
/// Order of a run: open read-write (never creating a file), prove the expected tables exist, copy the database to
/// <c>&lt;file&gt;.uu-backup</c> next to it, delete in one transaction, optionally compact (Chromium), then remove the
/// copy. Any error after the transaction began restores the copy over the database and removes it.
/// </para>
/// </summary>
internal static class BrowserDatabaseCleaner
{
    internal const string BackupSuffix = ".uu-backup";

    private const int BusySeconds = 5;

    private sealed record Plan(string[] RequiredTables, string[] DeleteTables, string? ExtraDelete, bool Vacuum);

    // Children before parents; only the tables of the browser's own schema, every one a plain name.
    private static readonly Plan ChromiumHistoryPlan = new(
        ["urls", "visits"],
        [
            "keyword_search_terms", "segment_usage", "segments", "visit_source", "content_annotations",
            "context_annotations", "cluster_visit_duplicates", "clusters_and_visits", "cluster_keywords", "clusters",
            "visited_links", "visits", "urls",
        ],
        null, Vacuum: true);

    private static readonly Plan ChromiumDownloadsPlan = new(
        ["downloads"],
        ["downloads_url_chains", "downloads_slices", "downloads_reroute_info", "downloads"],
        null, Vacuum: true);

    // The download list of Firefox is annotations of the visited address: only those rows go, bookmarks and visits stay.
    private static readonly Plan FirefoxDownloadsPlan = new(
        ["moz_annos", "moz_anno_attributes"],
        [],
        "DELETE FROM moz_annos WHERE anno_attribute_id IN (SELECT id FROM moz_anno_attributes WHERE name LIKE 'downloads/%')",
        Vacuum: false);

    private static Plan PlanFor(BrowserDatabaseOperation operation) => operation switch
    {
        BrowserDatabaseOperation.ChromiumHistory => ChromiumHistoryPlan,
        BrowserDatabaseOperation.ChromiumDownloads => ChromiumDownloadsPlan,
        BrowserDatabaseOperation.FirefoxDownloadAnnotations => FirefoxDownloadsPlan,
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
    };

    private static string ConnectionString(string path, SqliteOpenMode mode) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            DefaultTimeout = BusySeconds,
        }.ToString();

    /// <summary>
    /// What the cleanup would free, estimated without changing anything. The file is opened immutable (no lock
    /// taken, no journal replayed, no side file written), so it also works while the browser is open; a database
    /// caught mid-write or not readable gives 0.
    /// </summary>
    public static long Measure(string path, BrowserDatabaseOperation operation)
    {
        try
        {
            if (!File.Exists(path))
                return 0;

            var uri = new Uri(path).AbsoluteUri + "?immutable=1";
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = uri, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            connection.Open();
            var plan = PlanFor(operation);
            var tables = ExistingTables(connection);
            if (!plan.RequiredTables.All(tables.Contains))
                return 0;

            if (plan.ExtraDelete is not null)
                return MeasureAnnotations(connection);

            var names = plan.DeleteTables.Where(tables.Contains).ToArray();
            return names.Length == 0 ? 0 : MeasureTables(connection, names, tables);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or UriFormatException
                                       or InvalidOperationException)
        {
            return 0;
        }
    }

    /// <summary>Cleans one database. <paramref name="afterModified"/> is a test seam called once the deletes are
    /// committed and before the compaction; an exception from it exercises the restore.</summary>
    public static BrowserDatabaseResult Clean(
        string path, BrowserDatabaseOperation operation, Action<string>? log = null, Action? afterModified = null)
    {
        var plan = PlanFor(operation);
        var backup = path + BackupSuffix;
        try
        {
            if (!File.Exists(path))
                return new BrowserDatabaseResult(BrowserDatabaseStatus.NothingToRemove, 0);

            // A copy left by a run that died: the database was never half-written (SQLite rolls back by itself), so it is stale.
            if (File.Exists(backup))
            {
                if ((File.GetAttributes(backup) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("The backup name is a link.");

                File.Delete(backup);
            }

            var before = new FileInfo(path).Length;
            using var connection = new SqliteConnection(ConnectionString(path, SqliteOpenMode.ReadWrite));
            connection.Open();
            Execute(connection, $"PRAGMA busy_timeout = {BusySeconds * 1000}");

            var tables = ExistingTables(connection);
            if (!plan.RequiredTables.All(tables.Contains))
            {
                log?.Invoke($"'{Path.GetFileName(path)}' lacks the expected tables; left alone.");
                return new BrowserDatabaseResult(BrowserDatabaseStatus.NotRecognised, 0, "schema");
            }

            var existing = plan.DeleteTables.Where(tables.Contains).ToArray();
            if (!HasRows(connection, existing, plan.ExtraDelete is not null))
                return new BrowserDatabaseResult(BrowserDatabaseStatus.NothingToRemove, 0);

            var estimate = plan.ExtraDelete is not null ? MeasureAnnotations(connection) : 0;

            using (var copy = new SqliteConnection(ConnectionString(backup, SqliteOpenMode.ReadWriteCreate)))
            {
                copy.Open();
                connection.BackupDatabase(copy);
            }

            try
            {
                Execute(connection, "PRAGMA secure_delete = ON");
                using (var transaction = connection.BeginTransaction())
                {
                    // Table names are the constants of the plans above (never read from the file), so this text is fixed.
                    foreach (var table in existing)
                        Execute(connection, $"DELETE FROM \"{table}\"", transaction);

                    if (plan.ExtraDelete is not null)
                        Execute(connection, plan.ExtraDelete, transaction);

                    transaction.Commit();
                }

                afterModified?.Invoke();
                if (plan.Vacuum)
                    Execute(connection, "VACUUM");
            }
            catch (Exception ex)
            {
                connection.Close();
                log?.Invoke($"'{Path.GetFileName(path)}' cleanup failed ({ex.GetType().Name}); restoring the copy.");
                return Restore(path, backup, ex, log);
            }

            connection.Close();
            var freed = plan.Vacuum ? Math.Max(0, before - new FileInfo(path).Length) : estimate;
            TryDelete(backup);
            return new BrowserDatabaseResult(BrowserDatabaseStatus.Cleaned, freed);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException)
        {
            // Before the first change: the database is untouched, only a half-made copy may lie beside it.
            TryDelete(backup);
            log?.Invoke($"'{Path.GetFileName(path)}' could not be opened for cleanup ({ex.GetType().Name}): {ex.Message}");
            return new BrowserDatabaseResult(BrowserDatabaseStatus.Failed, 0, ex.GetType().Name);
        }
    }

    private static BrowserDatabaseResult Restore(string path, string backup, Exception cause, Action<string>? log)
    {
        try
        {
            using (var source = new SqliteConnection(ConnectionString(backup, SqliteOpenMode.ReadOnly)))
            using (var target = new SqliteConnection(ConnectionString(path, SqliteOpenMode.ReadWrite)))
            {
                source.Open();
                target.Open();
                source.BackupDatabase(target);
            }

            TryDelete(backup);
            return new BrowserDatabaseResult(BrowserDatabaseStatus.Failed, 0, cause.GetType().Name);
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException
                                       or InvalidOperationException)
        {
            log?.Invoke($"'{Path.GetFileName(path)}' could not be restored ({ex.GetType().Name}); the copy '{Path.GetFileName(backup)}' was kept.");
            return new BrowserDatabaseResult(BrowserDatabaseStatus.Failed, 0, cause.GetType().Name, BackupKept: true);
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy that cannot be removed now is replaced by the next run.
        }
    }

    /// <summary>A command over fixed statement text (never built from browser data).</summary>
    private static SqliteCommand NewCommand(SqliteConnection connection, string sql)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        return command;
    }

    private static void Execute(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        command.ExecuteNonQuery();
    }

    private static HashSet<string> ExistingTables(SqliteConnection connection)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        using var command = NewCommand(connection, "SELECT name FROM sqlite_master WHERE type = 'table'");
        using var reader = command.ExecuteReader();
        while (reader.Read())
            names.Add(reader.GetString(0));

        return names;
    }

    private static bool HasRows(SqliteConnection connection, string[] tables, bool downloadAnnotations)
    {
        if (downloadAnnotations)
            return MeasureAnnotations(connection) > 0;

        foreach (var table in tables)
        {
            using var command = NewCommand(connection, $"SELECT EXISTS(SELECT 1 FROM \"{table}\")");
            if (Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) != 0)
                return true;
        }

        return false;
    }

    /// <summary>
    /// The share of the file the named tables hold, estimated by row count (the bundled SQLite has no dbstat
    /// table): the in-use pages times the fraction of all rows that sit in these tables. 0 when the file is empty.
    /// </summary>
    private static long MeasureTables(SqliteConnection connection, string[] tables, HashSet<string> allTables)
    {
        var target = tables.Sum(t => RowCount(connection, t));
        if (target == 0)
            return 0;

        var total = allTables.Sum(t => RowCount(connection, t));
        using var command = NewCommand(connection,
            "SELECT (SELECT page_count FROM pragma_page_count) - (SELECT freelist_count FROM pragma_freelist_count), (SELECT page_size FROM pragma_page_size)");
        using var reader = command.ExecuteReader();
        if (!reader.Read() || total == 0)
            return 0;

        var used = reader.GetInt64(0) * reader.GetInt64(1);
        return (long)(used * ((double)target / total));
    }

    // Only names read from sqlite_master of this very file, quoted for SQLite; nothing here comes from outside.
    private static long RowCount(SqliteConnection connection, string table)
    {
        using var command = NewCommand(connection, "SELECT COUNT(*) FROM \"" + table.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"");
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Size of Firefox's download annotations: their stored text plus a small per-row overhead.</summary>
    private static long MeasureAnnotations(SqliteConnection connection)
    {
        using var command = NewCommand(connection,
            "SELECT COALESCE(SUM(LENGTH(COALESCE(content, '')) + 32), 0) FROM moz_annos " +
            "WHERE anno_attribute_id IN (SELECT id FROM moz_anno_attributes WHERE name LIKE 'downloads/%')");
        return Convert.ToInt64(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }
}

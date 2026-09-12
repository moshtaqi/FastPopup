using Microsoft.Data.Sqlite;

namespace FastPopup.Core.Storage;

/// <summary>
/// Owns the SQLite file and its schema. Every table is created by a numbered migration applied
/// inside a transaction and tracked with <c>PRAGMA user_version</c>, so upgrades are ordered and
/// an interrupted upgrade leaves the previous version intact.
/// </summary>
public sealed class AppDatabase : IDisposable
{
    /// <summary>
    /// Ordered schema steps. Append only: never edit a shipped entry, because existing installs
    /// have already run it. The names mirror the migration files described in the spec.
    /// </summary>
    private static readonly (string Name, string Sql)[] Migrations =
    [
        ("001_initial", """
            CREATE TABLE IF NOT EXISTS dictionary_cache (
                id          INTEGER PRIMARY KEY,
                provider    TEXT    NOT NULL,
                query_key   TEXT    NOT NULL,
                payload_json TEXT   NOT NULL,
                fetched_at  INTEGER NOT NULL,
                expires_at  INTEGER,
                UNIQUE(provider, query_key)
            );

            CREATE TABLE IF NOT EXISTS lookup_history (
                id           INTEGER PRIMARY KEY,
                query        TEXT    NOT NULL,
                looked_up_at INTEGER NOT NULL,
                provider     TEXT    NOT NULL,
                successful   INTEGER NOT NULL DEFAULT 1
            );

            CREATE INDEX IF NOT EXISTS ix_history_time ON lookup_history(looked_up_at DESC);
            """),

        ("002_favorites", """
            CREATE TABLE IF NOT EXISTS favorites (
                id         INTEGER PRIMARY KEY,
                query      TEXT    NOT NULL,
                entry_json TEXT,
                created_at INTEGER NOT NULL,
                notes      TEXT,
                UNIQUE(query)
            );

            CREATE INDEX IF NOT EXISTS ix_favorites_time ON favorites(created_at DESC);
            """),

        ("003_cache_expiration", """
            CREATE INDEX IF NOT EXISTS ix_cache_expiry ON dictionary_cache(expires_at);
            """),

        ("004_saved_word_tags", """
            ALTER TABLE favorites ADD COLUMN tags TEXT;
            ALTER TABLE favorites ADD COLUMN mastery INTEGER NOT NULL DEFAULT 0;
            """),
    ];

    private readonly SqliteConnection _connection;
    private readonly Lock _gate = new();

    private AppDatabase(SqliteConnection connection) => _connection = connection;

    /// <summary>Opens, and if needed creates, the database at <paramref name="path"/>.</summary>
    public static AppDatabase Open(string path)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
        }.ToString());

        connection.Open();

        using (var pragma = connection.CreateCommand())
        {
            // WAL keeps a lookup from blocking on a concurrent history write.
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";
            pragma.ExecuteNonQuery();
        }

        var database = new AppDatabase(connection);
        database.Migrate();
        return database;
    }

    /// <summary>An in-memory database, used by tests.</summary>
    public static AppDatabase OpenInMemory()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var database = new AppDatabase(connection);
        database.Migrate();
        return database;
    }

    public int SchemaVersion
    {
        get
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "PRAGMA user_version;";
            return Convert.ToInt32(command.ExecuteScalar());
        }
    }

    private void Migrate()
    {
        lock (_gate)
        {
            var applied = SchemaVersion;

            for (var version = applied; version < Migrations.Length; version++)
            {
                using var transaction = _connection.BeginTransaction();
                using var command = _connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = Migrations[version].Sql;
                command.ExecuteNonQuery();

                // PRAGMA does not accept parameters, and the value is an int we control.
                using var bump = _connection.CreateCommand();
                bump.Transaction = transaction;
                bump.CommandText = $"PRAGMA user_version = {version + 1};";
                bump.ExecuteNonQuery();

                transaction.Commit();
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> against the shared connection under a lock. SQLite connections
    /// are not thread safe, and lookups, history writes and cache pruning all arrive concurrently.
    /// </summary>
    internal T Execute<T>(Func<SqliteConnection, T> work)
    {
        lock (_gate)
            return work(_connection);
    }

    internal void Execute(Action<SqliteConnection> work)
    {
        lock (_gate)
            work(_connection);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _connection.Dispose();
        }

        SqliteConnection.ClearAllPools();
    }
}

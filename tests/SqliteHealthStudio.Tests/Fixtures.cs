using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace SqliteHealthStudio.Tests;

internal static class Repo
{
    public static string Root { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "sqlite-health-studio.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}

/// <summary>A temporary directory, deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Root = Path.Combine(Path.GetTempPath(), "shs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public string File(string name) => Path.Combine(Root, name);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // A locked file on Windows; the OS cleans the temp directory eventually.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Byte hash and modification time of a file, to prove an inspection changed nothing.</summary>
internal sealed record FileFingerprint(bool Exists, long Length, string Sha256, DateTime LastWriteUtc)
{
    public static FileFingerprint Of(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return new FileFingerprint(false, 0, "", default);
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new FileFingerprint(true, info.Length, Convert.ToHexString(SHA256.HashData(stream)), info.LastWriteTimeUtc);
    }
}

/// <summary>Builds the test databases at test time. Nothing here is committed.</summary>
internal static class Fixtures
{
    /// <summary>A value stored in fixture rows. Reports must never contain it.</summary>
    public const string Canary = "CANARY-row-value-5d1e-not-for-reports";

    public static SqliteConnection OpenWritable(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    public static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public static string Create(string path, string sql)
    {
        using var connection = OpenWritable(path);
        Execute(connection, sql);
        return path;
    }

    /// <summary>Two related tables with supporting indexes and no findings.</summary>
    public static string Healthy(string path) => Create(path, $"""
        PRAGMA journal_mode=DELETE;
        CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT UNIQUE);
        CREATE TABLE orders (id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL REFERENCES customers(id), total REAL, note TEXT);
        CREATE INDEX orders_customer ON orders(customer_id);
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 200)
        INSERT INTO customers (id, name, email) SELECT i, '{Canary} ' || i, 'user' || i || '@example.invalid' FROM n;
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 1000)
        INSERT INTO orders (customer_id, total, note) SELECT 1 + i % 200, i * 1.5, '{Canary}' FROM n;
        """);

    /// <summary>A database that triggers every observation rule and has foreign key violations.</summary>
    public static string WithFindings(string path) => Create(path, $"""
        PRAGMA journal_mode=DELETE;
        PRAGMA foreign_keys=OFF;
        CREATE TABLE authors (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
        CREATE TABLE books (id INTEGER PRIMARY KEY, author_id INTEGER REFERENCES authors(id), title TEXT, year INTEGER);
        CREATE INDEX books_title ON books(title);
        CREATE INDEX books_title_again ON books(title);
        CREATE INDEX books_year ON books(year);
        CREATE INDEX books_year_title ON books(year, title);
        CREATE TABLE audit_log (at TEXT, message TEXT);
        CREATE TABLE scratch (id INTEGER PRIMARY KEY, payload BLOB);
        INSERT INTO authors (id, name) VALUES (1, '{Canary}'), (2, 'Author Two');
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 300)
        INSERT INTO books (author_id, title, year) SELECT 1 + i % 2, '{Canary} ' || i, 1990 + i % 30 FROM n;
        INSERT INTO books (author_id, title, year) VALUES (99, 'orphan one', 2000), (98, 'orphan two', 2001);
        INSERT INTO audit_log VALUES ('2026-01-01', '{Canary}');
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 400)
        INSERT INTO scratch (payload) SELECT randomblob(2000) FROM n;
        DELETE FROM scratch;
        """);

    /// <summary>A foreign key whose parent column is not unique: foreign_key_check fails with "foreign key mismatch".</summary>
    public static string ForeignKeyMismatch(string path) => Create(path, """
        PRAGMA foreign_keys=OFF;
        CREATE TABLE parent (id INTEGER PRIMARY KEY, code TEXT);
        CREATE TABLE child (id INTEGER PRIMARY KEY, parent_code TEXT REFERENCES parent(code));
        INSERT INTO parent VALUES (1, 'a');
        INSERT INTO child VALUES (1, 'a');
        """);

    /// <summary>A valid database file with no tables (one page).</summary>
    public static string EmptySchema(string path) => Create(path, "PRAGMA user_version=7;");

    /// <summary>A WAL-mode database. The returned connection keeps the -wal file populated; dispose it to close.</summary>
    public static SqliteConnection WalWithPendingFrames(string path)
    {
        var connection = OpenWritable(path);
        Execute(connection, $"""
            PRAGMA journal_mode=WAL;
            PRAGMA wal_autocheckpoint=0;
            CREATE TABLE events (id INTEGER PRIMARY KEY, kind TEXT, body TEXT);
            CREATE INDEX events_kind ON events(kind);
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 500)
            INSERT INTO events (kind, body) SELECT 'k' || (i % 7), '{Canary}' FROM n;
            """);
        return connection;
    }

    /// <summary>A copy of a multi-page database with one index page overwritten with garbage.</summary>
    public static string Malformed(string path)
    {
        Create(path, """
            PRAGMA journal_mode=DELETE;
            CREATE TABLE items (id INTEGER PRIMARY KEY, label TEXT);
            CREATE INDEX items_label ON items(label);
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 3000)
            INSERT INTO items (label) SELECT printf('label-%06d-%s', i, hex(randomblob(8))) FROM n;
            """);
        long root;
        long pageSize;
        using (var connection = OpenWritable(path))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT rootpage FROM sqlite_schema WHERE name = 'items_label'";
            root = (long)command.ExecuteScalar()!;
            command.CommandText = "PRAGMA page_size";
            pageSize = (long)command.ExecuteScalar()!;
        }

        SqliteConnection.ClearAllPools();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        stream.Position = (root - 1) * pageSize + 8;
        var garbage = new byte[pageSize - 8];
        new Random(42).NextBytes(garbage);
        stream.Write(garbage);
        return path;
    }

    /// <summary>A database of roughly 25 MiB, enough for time limits and cancellation to bite.</summary>
    public static string Large(string path) => Create(path, """
        PRAGMA journal_mode=DELETE;
        CREATE TABLE measurements (id INTEGER PRIMARY KEY, sensor TEXT, reading REAL, raw BLOB);
        CREATE INDEX measurements_sensor ON measurements(sensor, reading);
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 60000)
        INSERT INTO measurements (sensor, reading, raw) SELECT 'sensor-' || (i % 97), i * 0.25, randomblob(300) FROM n;
        """);
}

/// <summary>Reports progress synchronously on the inspecting thread (Progress&lt;T&gt; would post asynchronously).</summary>
internal sealed class SyncProgress<T>(Action<T> action) : IProgress<T>
{
    public void Report(T value) => action(value);
}

/// <summary>The large database is built once per test class.</summary>
public sealed class LargeDatabase : IDisposable
{
    private readonly TempDir _dir = new();

    public LargeDatabase() => Path = Fixtures.Large(_dir.File("large.sqlite"));

    public string Path { get; }

    public void Dispose() => _dir.Dispose();
}

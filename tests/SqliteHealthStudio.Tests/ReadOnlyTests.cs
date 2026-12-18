using Microsoft.Data.Sqlite;
using SqliteHealthStudio.Core;
using SqliteHealthStudio.Core.Sql;

namespace SqliteHealthStudio.Tests;

/// <summary>The inspected database must never change: bytes, hash and modification time.</summary>
public class ReadOnlyTests
{
    private static InspectionReport FullInspection(string path) =>
        new DatabaseInspector().Inspect(path, new InspectionOptions { BusyTimeout = TimeSpan.FromSeconds(1) },
            cancellationToken: TestContext.Current.CancellationToken);

    public static TheoryData<string> Kinds => ["healthy", "findings", "malformed", "mismatch", "empty-schema"];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void FullInspectionChangesNothing(string kind)
    {
        using var dir = new TempDir();
        var path = dir.File(kind + ".sqlite");
        _ = kind switch
        {
            "healthy" => Fixtures.Healthy(path),
            "findings" => Fixtures.WithFindings(path),
            "malformed" => Fixtures.Malformed(path),
            "mismatch" => Fixtures.ForeignKeyMismatch(path),
            _ => Fixtures.EmptySchema(path),
        };
        SqliteConnection.ClearAllPools();
        var before = FileFingerprint.Of(path);
        var filesBefore = Directory.GetFiles(dir.Root).Order(StringComparer.Ordinal).ToList();

        FullInspection(path);
        FullInspection(path);

        Assert.Equal(before, FileFingerprint.Of(path));
        Assert.Equal(filesBefore, Directory.GetFiles(dir.Root).Order(StringComparer.Ordinal).ToList());
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void SchemaComparisonChangesNeitherFile(string kind)
    {
        using var dir = new TempDir();
        var left = Fixtures.Healthy(dir.File("left.sqlite"));
        var right = dir.File(kind + ".sqlite");
        _ = kind switch
        {
            "healthy" => Fixtures.Create(right, "CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT); CREATE VIEW v AS SELECT * FROM customers;"),
            "findings" => Fixtures.WithFindings(right),
            "malformed" => Fixtures.Malformed(right),
            "mismatch" => Fixtures.ForeignKeyMismatch(right),
            _ => Fixtures.EmptySchema(right),
        };
        SqliteConnection.ClearAllPools();
        var before = (FileFingerprint.Of(left), FileFingerprint.Of(right));
        var filesBefore = Directory.GetFiles(dir.Root).Order(StringComparer.Ordinal).ToList();

        var comparer = new Core.Comparison.SchemaComparer();
        comparer.Compare(left, right, cancellationToken: TestContext.Current.CancellationToken);
        comparer.Compare(right, left, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(before, (FileFingerprint.Of(left), FileFingerprint.Of(right)));
        Assert.Equal(filesBefore, Directory.GetFiles(dir.Root).Order(StringComparer.Ordinal).ToList());
    }

    [Fact]
    public void WalDatabaseWithActiveWriterIsUnchanged()
    {
        using var dir = new TempDir();
        var path = dir.File("wal.sqlite");
        using var writer = Fixtures.WalWithPendingFrames(path);
        var main = FileFingerprint.Of(path);
        var wal = FileFingerprint.Of(path + "-wal");
        Assert.True(wal.Length > 0);

        var report = FullInspection(path);

        Assert.Equal(OverallStatus.Healthy, report.Status);
        Assert.Equal(main, FileFingerprint.Of(path));
        Assert.Equal(wal, FileFingerprint.Of(path + "-wal"));
    }

    [Fact]
    public void ClosedWalDatabaseMainFileIsUnchanged()
    {
        using var dir = new TempDir();
        var path = dir.File("wal-closed.sqlite");
        using (Fixtures.WalWithPendingFrames(path))
        {
        }

        SqliteConnection.ClearAllPools();
        Assert.False(File.Exists(path + "-wal"));
        var main = FileFingerprint.Of(path);

        var report = FullInspection(path);

        Assert.Equal(OverallStatus.Healthy, report.Status);
        Assert.Equal(500, report.Schema.Tables.Single(t => t.Name == "events").RowCount);
        Assert.Equal(main, FileFingerprint.Of(path));
        // SQLite may create the -wal and -shm files for a WAL database even on a read-only connection.
        // The -wal it leaves behind is empty: no checkpoint ran and nothing was written to it.
        var leftover = new FileInfo(path + "-wal");
        Assert.True(!leftover.Exists || leftover.Length == 0, $"-wal has {leftover.Length} bytes");
    }

    [Fact]
    public void SessionIsHardened()
    {
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("h.sqlite"));
        var before = FileFingerprint.Of(path);
        using (var session = ReadOnlySession.Open(path, new InspectionOptions()))
        {
            Assert.Equal(1, session.ScalarInt64(Statements.QueryOnly, CancellationToken.None));
            Assert.Equal(1000, session.ScalarInt64(Statements.CountRows("orders"), CancellationToken.None));
            Assert.Equal(0, session.DeniedActions);
        }

        Assert.Equal(before, FileFingerprint.Of(path));
    }

    [Theory]
    [InlineData("VACUUM")]
    [InlineData("REINDEX")]
    [InlineData("ANALYZE")]
    [InlineData("PRAGMA journal_mode=DELETE")]
    [InlineData("PRAGMA user_version=5")]
    [InlineData("PRAGMA writable_schema=ON")]
    [InlineData("PRAGMA wal_checkpoint(TRUNCATE)")]
    [InlineData("PRAGMA integrity_check(1); DROP TABLE orders")]
    [InlineData("DELETE FROM orders")]
    [InlineData("INSERT INTO customers (name) VALUES ('x')")]
    [InlineData("CREATE TABLE t (a)")]
    [InlineData("ATTACH DATABASE 'other.sqlite' AS other")]
    [InlineData("SELECT load_extension('evil')")]
    [InlineData("SELECT * FROM customers")]
    [InlineData("select count(*) from main.\"orders\"")]
    public void StatementsOutsideTheAllowlistAreRefused(string sql)
    {
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("h.sqlite"));
        var before = FileFingerprint.Of(path);
        using (var session = ReadOnlySession.Open(path, new InspectionOptions()))
        {
            Assert.False(Statements.IsAllowed(sql));
            Assert.Throws<StatementNotAllowedException>(() => session.Query(sql, CancellationToken.None));
        }

        Assert.Equal(before, FileFingerprint.Of(path));
    }

    [Theory]
    [InlineData("VACUUM")]
    [InlineData("REINDEX")]
    [InlineData("ANALYZE")]
    [InlineData("PRAGMA journal_mode=DELETE")]
    [InlineData("PRAGMA user_version=5")]
    [InlineData("PRAGMA writable_schema=ON")]
    [InlineData("PRAGMA wal_checkpoint(TRUNCATE)")]
    [InlineData("PRAGMA query_only=OFF")]
    [InlineData("DELETE FROM orders")]
    [InlineData("UPDATE customers SET name = 'x'")]
    [InlineData("CREATE TABLE t (a)")]
    [InlineData("CREATE TEMP TABLE t (a)")]
    [InlineData("DROP INDEX orders_customer")]
    [InlineData("ATTACH DATABASE 'other.sqlite' AS other")]
    [InlineData("SELECT load_extension('evil')")]
    public void LowerLayersRefuseWritesEvenWithoutTheAllowlist(string sql)
    {
        // Bypasses the allowlist with a raw command on the hardened connection to prove the authorizer,
        // query_only and the read-only open still stop the statement.
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("h.sqlite"));
        var before = FileFingerprint.Of(path);
        using (var session = ReadOnlySession.Open(path, new InspectionOptions()))
        {
            var ex = Assert.Throws<SqliteException>(() => session.ExecuteWithoutAllowlistForTests(sql));
            Assert.Contains(ex.SqliteErrorCode, new[] { 1, 8, 23 }); // SQLITE_ERROR (not authorized), READONLY, AUTH
        }

        Assert.Equal(before, FileFingerprint.Of(path));
        Assert.False(File.Exists(dir.File("other.sqlite")));
    }

    [Fact]
    public void AllowlistAcceptsGeneratedStatements()
    {
        Assert.True(Statements.IsAllowed(Statements.IntegrityCheck(100)));
        Assert.True(Statements.IsAllowed(Statements.QuickCheck(1)));
        Assert.True(Statements.IsAllowed(Statements.ForeignKeyCheck("a\"b); VACUUM; --")));
        Assert.True(Statements.IsAllowed(Statements.CountRows("x\" ; DELETE FROM y; --")));
        Assert.True(Statements.IsAllowed(Statements.Dbstat));
        Assert.False(Statements.IsAllowed("PRAGMA integrity_check(0)"));
        Assert.False(Statements.IsAllowed("PRAGMA integrity_check(100000)"));
        Assert.False(Statements.IsAllowed("PRAGMA foreign_key_check(\"a\"); VACUUM"));
        Assert.True(Statements.IsAllowed("PRAGMA foreign_key_check(\"a\"\"); VACUUM\")")); // one identifier: a"); VACUUM
        Assert.Equal("\"a\"\"b\"", Statements.QuoteIdentifier("a\"b"));
        Assert.Throws<ArgumentException>(() => Statements.QuoteIdentifier("a\0b"));
    }

    [Theory]
    [InlineData("page_count", null, true)]
    [InlineData("page_count", "5", false)]
    [InlineData("journal_mode", null, true)]
    [InlineData("journal_mode", "wal", false)]
    [InlineData("user_version", "1", false)]
    [InlineData("integrity_check", "100", true)]
    [InlineData("integrity_check", "main", false)]
    [InlineData("index_list", "orders", true)]
    [InlineData("writable_schema", null, false)]
    [InlineData("wal_checkpoint", null, false)]
    [InlineData("optimize", null, false)]
    [InlineData("incremental_vacuum", null, false)]
    public void AuthorizerAllowsOnlyReadingPragmas(string name, string? argument, bool allowed) =>
        Assert.Equal(allowed, ReadOnlySession.IsAllowedPragma(name, argument));

    [Fact]
    public void UriEscapesSpecialCharacters()
    {
        var uri = SqliteUri.ForReadOnly(Path.Combine(Path.GetTempPath(), "a b#c%d.sqlite"), immutable: false);
        Assert.StartsWith("file:///", uri, StringComparison.Ordinal);
        Assert.EndsWith("a%20b%23c%25d.sqlite?mode=ro", uri, StringComparison.Ordinal);
        Assert.EndsWith("?mode=ro&immutable=1", SqliteUri.ForReadOnly("x.sqlite", immutable: true), StringComparison.Ordinal);
    }
}

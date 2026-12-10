using Microsoft.Data.Sqlite;
using SqliteHealthStudio.Core;

namespace SqliteHealthStudio.Tests;

public class InspectorTests
{
    private static readonly InspectionOptions Fast = new() { BusyTimeout = TimeSpan.FromSeconds(1) };

    private static InspectionReport Inspect(string path, InspectionOptions? options = null) =>
        new DatabaseInspector().Inspect(path, options ?? Fast, cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public void HealthyDatabaseIsHealthy()
    {
        using var dir = new TempDir();
        var report = Inspect(Fixtures.Healthy(dir.File("healthy.sqlite")));

        Assert.Equal(OverallStatus.Healthy, report.Status);
        Assert.Equal(CheckStatus.Ok, report.Open.Status);
        Assert.Equal(CheckStatus.Ok, report.Integrity.Status);
        Assert.Equal(["ok"], report.Integrity.Messages.DefaultIfEmpty("ok"));
        Assert.Equal(CheckStatus.Ok, report.ForeignKeys.Status);
        Assert.Single(report.ForeignKeys.Definitions);
        Assert.False(report.Cancelled);
        Assert.Equal("delete", report.Settings!.JournalMode);

        var customers = Assert.Single(report.Schema.Tables, t => t.Name == "customers");
        Assert.Equal(200, customers.RowCount);
        Assert.True(customers.HasRowidAlias);
        Assert.Equal(["id"], customers.PrimaryKey);
        var orders = Assert.Single(report.Schema.Tables, t => t.Name == "orders");
        Assert.Equal(1000, orders.RowCount);
        Assert.Equal(1, orders.ForeignKeyCount);
        Assert.Contains(report.Schema.Indexes, i => i.Name == "orders_customer" && i.Columns.Single().Name == "customer_id");
        Assert.Contains(report.Schema.Indexes, i => i.Table == "customers" && i.Origin == "u" && i.Unique);
        Assert.DoesNotContain(report.Observations, o => o.Severity == ObservationSeverity.Consider);
    }

    [Fact]
    public void SizeBreakdownUsesDbstatOrSaysItIsUnsupported()
    {
        using var dir = new TempDir();
        var report = Inspect(Fixtures.Healthy(dir.File("healthy.sqlite")));
        var breakdown = report.Storage.Breakdown;
        if (report.Engine!.DbstatAvailable)
        {
            Assert.Equal(CheckStatus.Ok, breakdown.Status);
            Assert.Contains(breakdown.Objects, o => o.Name == "orders" && o.Kind == "table" && o.Pages > 0);
            Assert.Contains(breakdown.Objects, o => o.Name == "orders_customer" && o.Kind == "index" && o.Table == "orders");
            Assert.Equal(report.Settings!.PageCount, breakdown.Objects.Sum(o => o.Pages) + breakdown.UnattributedPages);
            Assert.NotNull(report.Schema.Tables.Single(t => t.Name == "orders").SizeBytes);
        }
        else
        {
            Assert.Equal(CheckStatus.NotSupported, breakdown.Status);
            Assert.Contains("Not supported by this SQLite build", breakdown.Message, StringComparison.Ordinal);
            Assert.Empty(breakdown.Objects);
        }
    }

    [Fact]
    public void BundledSqliteHasNoDbstat()
    {
        // The SQLite bundled by SQLitePCLRaw.bundle_e_sqlite3 2.1 is built without SQLITE_ENABLE_DBSTAT_VTAB, and the
        // README says so. If a dependency update adds dbstat, this test fails so the documentation gets updated.
        using var dir = new TempDir();
        var report = Inspect(Fixtures.EmptySchema(dir.File("empty.sqlite")));
        Assert.False(report.Engine!.DbstatAvailable);
        Assert.DoesNotContain("ENABLE_DBSTAT_VTAB", report.Engine.RelevantCompileOptions);
        Assert.True(report.Engine.ExtensionLoadingDisabled);
    }

    [Fact]
    public void FindingsAreReportedWithRulesAndEvidence()
    {
        using var dir = new TempDir();
        var report = Inspect(Fixtures.WithFindings(dir.File("findings.sqlite")));

        Assert.Equal(OverallStatus.Problems, report.Status);
        Assert.Equal(CheckStatus.Ok, report.Integrity.Status);
        Assert.Equal(CheckStatus.Problem, report.ForeignKeys.Status);
        var violation = Assert.Single(report.ForeignKeys.Violations);
        Assert.Equal(("books", "authors", 2L, false), (violation.Table, violation.ParentTable, violation.Count, violation.Truncated));

        var rules = report.Observations.Select(o => (o.RuleId, o.Subject)).ToList();
        Assert.Contains((IndexAnalyzer.DuplicateIndex, "books_title"), rules);
        Assert.Contains((IndexAnalyzer.PrefixIndex, "books_year"), rules);
        Assert.Contains((IndexAnalyzer.ForeignKeyWithoutIndex, "books"), rules);
        Assert.Contains((IndexAnalyzer.TableWithoutPrimaryKey, "audit_log"), rules);
        Assert.Contains((IndexAnalyzer.HighFreelistRatio, "freelist"), rules);
        Assert.Contains((IndexAnalyzer.NoPlannerStatistics, "sqlite_stat1"), rules);
        Assert.DoesNotContain(rules, r => r.Subject == "books_title_again" && r.RuleId == IndexAnalyzer.PrefixIndex);
        Assert.All(report.Observations, o =>
        {
            Assert.NotEmpty(o.Evidence);
            Assert.False(string.IsNullOrWhiteSpace(o.Explanation));
            Assert.False(string.IsNullOrWhiteSpace(o.Caveat));
            Assert.DoesNotContain("drop", o.Title, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Equal(report.Observations.OrderBy(o => o.RuleId, StringComparer.Ordinal).ThenBy(o => o.Subject, StringComparer.Ordinal).Select(o => o.Title),
            report.Observations.Select(o => o.Title));
    }

    [Fact]
    public void ForeignKeyMismatchIsADefinitionError()
    {
        using var dir = new TempDir();
        var report = Inspect(Fixtures.ForeignKeyMismatch(dir.File("mismatch.sqlite")));
        Assert.Equal(CheckStatus.Problem, report.ForeignKeys.Status);
        var error = Assert.Single(report.ForeignKeys.DefinitionErrors);
        Assert.Equal("child", error.Table);
        Assert.Contains("foreign key mismatch", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ZeroByteFileIsAnEmptyDatabase()
    {
        using var dir = new TempDir();
        var path = dir.File("zero.sqlite");
        File.WriteAllBytes(path, []);
        var report = Inspect(path);

        Assert.Equal(OverallStatus.Healthy, report.Status);
        Assert.Contains(report.Notices, n => n.Code == "EMPTY-FILE");
        Assert.Empty(report.Schema.Tables);
        Assert.Equal(0, report.Settings!.PageCount);
        Assert.Equal(0, new FileInfo(path).Length);
    }

    [Fact]
    public void DatabaseWithoutTablesIsHealthy()
    {
        using var dir = new TempDir();
        var report = Inspect(Fixtures.EmptySchema(dir.File("empty.sqlite")));
        Assert.Equal(OverallStatus.Healthy, report.Status);
        Assert.Empty(report.Schema.Tables);
        Assert.Empty(report.Observations);
        Assert.Equal(7, report.Settings!.UserVersion);
        Assert.Equal(7, report.Header!.UserVersion);
    }

    [Fact]
    public void MalformedDatabaseReportsIntegrityErrorsWithoutThrowing()
    {
        using var dir = new TempDir();
        var report = Inspect(Fixtures.Malformed(dir.File("malformed.sqlite")));

        Assert.Equal(OverallStatus.Problems, report.Status);
        Assert.Equal(CheckStatus.Problem, report.Integrity.Status);
        Assert.NotEmpty(report.Integrity.Messages);
        Assert.DoesNotContain("ok", report.Integrity.Messages);
    }

    [Fact]
    public void QuickCheckAlsoFindsCorruption()
    {
        using var dir = new TempDir();
        var report = Inspect(Fixtures.Malformed(dir.File("malformed.sqlite")), Fast with { IntegrityCheck = IntegrityCheckMode.Quick, MaxIntegrityErrors = 3 });
        Assert.Equal(IntegrityCheckMode.Quick, report.Integrity.Mode);
        Assert.Equal(CheckStatus.Problem, report.Integrity.Status);
        Assert.InRange(report.Integrity.Messages.Count, 1, 3);
    }

    [Fact]
    public void TruncatedDatabaseDoesNotThrow()
    {
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("truncated.sqlite"));
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
        {
            stream.SetLength(stream.Length / 2);
        }

        var report = Inspect(path);
        Assert.Contains(report.Status, new[] { OverallStatus.Problems, OverallStatus.Unreadable });
        Assert.NotEqual(CheckStatus.Ok, report.Integrity.Status);
    }

    [Theory]
    [InlineData("random")]
    [InlineData("short-header")]
    [InlineData("text")]
    public void NonDatabaseFilesAreUnreadable(string kind)
    {
        using var dir = new TempDir();
        var path = dir.File(kind + ".sqlite");
        byte[] bytes = kind switch
        {
            "random" => RandomBytes(8192),
            "short-header" => "SQLite format 3\0"u8.ToArray().Concat(new byte[20]).ToArray(),
            _ => "id,name\n1,example\n"u8.ToArray(),
        };
        File.WriteAllBytes(path, bytes);

        var report = Inspect(path);
        Assert.Equal(OverallStatus.Unreadable, report.Status);
        Assert.Equal(CheckStatus.Failed, report.Open.Status);
        Assert.Equal(CheckStatus.Skipped, report.Integrity.Status);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void MissingFileAndDirectoryAreUnreadable()
    {
        using var dir = new TempDir();
        var missing = Inspect(dir.File("missing.sqlite"));
        Assert.Equal(OverallStatus.Unreadable, missing.Status);
        Assert.Contains("does not exist", missing.Summary, StringComparison.Ordinal);
        Assert.False(File.Exists(dir.File("missing.sqlite")));

        var directory = Inspect(dir.Root);
        Assert.Equal(OverallStatus.Unreadable, directory.Status);
        Assert.Contains("directory", directory.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void LockedDatabaseIsReportedGracefully()
    {
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("locked.sqlite"));
        using var holder = Fixtures.OpenWritable(path);
        Fixtures.Execute(holder, "BEGIN EXCLUSIVE; INSERT INTO customers (name) VALUES ('pending');");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var report = Inspect(path);
        watch.Stop();

        Assert.Equal(OverallStatus.Unreadable, report.Status);
        Assert.Equal(CheckStatus.Failed, report.Open.Status);
        Assert.Contains("locked", report.Open.Message, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"took {watch.Elapsed}");

        Fixtures.Execute(holder, "ROLLBACK;");
        Assert.Equal(OverallStatus.Healthy, Inspect(path).Status);
    }

    [Fact]
    public void WalDatabaseIsReadWithPendingFrames()
    {
        using var dir = new TempDir();
        var path = dir.File("wal.sqlite");
        using var writer = Fixtures.WalWithPendingFrames(path);
        Assert.True(new FileInfo(path + "-wal").Length > 0);

        var report = Inspect(path);
        Assert.Equal(OverallStatus.Healthy, report.Status);
        Assert.Equal("wal", report.Settings!.JournalMode);
        Assert.True(report.Header!.IsWalMode);
        Assert.True(report.File.Wal.Exists);
        Assert.Contains(report.Notices, n => n.Code == "WAL-MODE");
        Assert.Equal(500, report.Schema.Tables.Single(t => t.Name == "events").RowCount);
    }

    [Fact]
    public void SnapshotNoticeDependsOnOption()
    {
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("h.sqlite"));
        Assert.Contains(Inspect(path).Notices, n => n.Code == "SNAPSHOT");
        var report = Inspect(path, Fast with { ConsistentSnapshot = false });
        Assert.Contains(report.Notices, n => n.Code == "NO-SNAPSHOT" && n.Severity == NoticeSeverity.Warning);
        Assert.Equal(OverallStatus.Healthy, report.Status);
    }

    [Fact]
    public void ImmutableOptionOpensAndWarns()
    {
        using var dir = new TempDir();
        var report = Inspect(Fixtures.Healthy(dir.File("h.sqlite")), Fast with { Immutable = true });
        Assert.Equal(OverallStatus.Healthy, report.Status);
        Assert.Contains(report.Notices, n => n.Code == "IMMUTABLE");
    }

    [Theory]
    [InlineData("with space.sqlite")]
    [InlineData("hash#and?query%25.sqlite")]
    [InlineData("ünïcödé-数据.sqlite")]
    public void UnusualFileNamesOpen(string name)
    {
        if (OperatingSystem.IsWindows() && name.Contains('?', StringComparison.Ordinal))
        {
            name = name.Replace('?', '_');
        }

        using var dir = new TempDir();
        var report = Inspect(Fixtures.Healthy(dir.File(name)));
        Assert.Equal(OverallStatus.Healthy, report.Status);
        Assert.Equal(name, report.File.FileName);
    }

    [Fact]
    public void HostileIdentifiersAreQuoted()
    {
        using var dir = new TempDir();
        var path = Fixtures.Create(dir.File("names.sqlite"), """
            PRAGMA foreign_keys=OFF;
            CREATE TABLE "we""ird; DROP TABLE x;--" (id INTEGER PRIMARY KEY, "<b>col</b>" TEXT);
            CREATE TABLE "<script>alert(1)</script>" (id INTEGER PRIMARY KEY, ref INTEGER REFERENCES "we""ird; DROP TABLE x;--"(id));
            INSERT INTO "we""ird; DROP TABLE x;--" VALUES (1, 'a');
            INSERT INTO "<script>alert(1)</script>" VALUES (1, 1), (2, 5);
            """);
        var report = Inspect(path);
        Assert.Equal(1, report.Schema.Tables.Single(t => t.Name == "we\"ird; DROP TABLE x;--").RowCount);
        Assert.Equal(2, report.Schema.Tables.Single(t => t.Name == "<script>alert(1)</script>").RowCount);
        Assert.Equal(1, Assert.Single(report.ForeignKeys.Violations).Count);
    }

    [Fact]
    public void OptionsAreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InspectionOptions { MaxIntegrityErrors = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new InspectionOptions { IntegrityTimeLimit = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new InspectionOptions { MaxForeignKeyViolationsPerTable = -1 }.Validate());
        new InspectionOptions().Validate();
    }

    [Fact]
    public void ForeignKeyViolationReadingStopsAtTheLimit()
    {
        using var dir = new TempDir();
        var path = Fixtures.Create(dir.File("many.sqlite"), """
            PRAGMA foreign_keys=OFF;
            CREATE TABLE p (id INTEGER PRIMARY KEY);
            CREATE TABLE c (id INTEGER PRIMARY KEY, p_id INTEGER REFERENCES p(id));
            CREATE INDEX c_p ON c(p_id);
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 50) INSERT INTO c (p_id) SELECT i FROM n;
            """);
        var report = Inspect(path, Fast with { MaxForeignKeyViolationsPerTable = 10 });
        var group = Assert.Single(report.ForeignKeys.Violations);
        Assert.Equal(10, group.Count);
        Assert.True(group.Truncated);
        Assert.Contains("at least", report.ForeignKeys.Message, StringComparison.Ordinal);
    }

    private static byte[] RandomBytes(int length)
    {
        var bytes = new byte[length];
        new Random(7).NextBytes(bytes);
        return bytes;
    }
}

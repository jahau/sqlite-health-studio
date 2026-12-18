using Microsoft.Data.Sqlite;
using SqliteHealthStudio.Core;
using SqliteHealthStudio.Core.Comparison;
using SqliteHealthStudio.Core.Sql;

namespace SqliteHealthStudio.Tests;

/// <summary>Schema comparison of synthetic database pairs generated at run time.</summary>
public class SchemaComparisonTests
{
    private static SchemaComparison Compare(string left, string right, SchemaComparisonOptions? options = null) =>
        new SchemaComparer().Compare(left, right, options ?? new SchemaComparisonOptions { BusyTimeout = TimeSpan.FromSeconds(1) },
            TestContext.Current.CancellationToken);

    private static SchemaComparison CompareSql(TempDir dir, string leftSql, string rightSql) =>
        Compare(Fixtures.Create(dir.File("left.sqlite"), leftSql), Fixtures.Create(dir.File("right.sqlite"), rightSql));

    private static SchemaDifference Single(SchemaComparison c, SchemaObjectType type, SchemaChange change, string name, string? property = null) =>
        Assert.Single(c.Differences, d => d.ObjectType == type && d.Change == change && d.Name == name && d.Property == property);

    [Fact]
    public void IdenticalSchemasWithDifferentRowsAreIdentical()
    {
        using var dir = new TempDir();
        var left = Fixtures.Healthy(dir.File("a.sqlite"));
        var right = Fixtures.Create(dir.File("b.sqlite"), """
            CREATE TABLE customers (id INTEGER PRIMARY KEY, name TEXT NOT NULL, email TEXT UNIQUE);
            CREATE TABLE orders (id INTEGER PRIMARY KEY, customer_id INTEGER NOT NULL REFERENCES customers(id), total REAL, note TEXT);
            CREATE INDEX orders_customer ON orders(customer_id);
            """);

        var c = Compare(left, right);

        Assert.Equal(ComparisonStatus.Identical, c.Status);
        Assert.Empty(c.Differences);
        Assert.Equal(new DifferenceCounts(0, 0, 0), c.Counts);
        Assert.Equal(CheckStatus.Ok, c.Left.Status);
        Assert.Equal(2, c.Left.TableCount);
        Assert.Equal(2, c.Right.IndexCount); // orders_customer and the UNIQUE constraint on email
        Assert.StartsWith("The schemas are identical", c.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void FormattingAndCommentsAreNotDifferences()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            "CREATE TABLE t (a INTEGER, b TEXT); CREATE VIEW v AS SELECT a, b FROM t WHERE a > 1;",
            """
            CREATE TABLE t (
                a INTEGER, -- the key
                b TEXT     /* a label */
            );
            CREATE VIEW v AS
                SELECT a,b
                FROM t
                WHERE a > 1;
            """);

        Assert.Equal(ComparisonStatus.Identical, c.Status);
    }

    [Fact]
    public void TablesAddedRemovedAndChanged()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            "CREATE TABLE kept (id INTEGER PRIMARY KEY, a TEXT); CREATE TABLE dropped (x); CREATE INDEX dropped_x ON dropped(x);",
            "CREATE TABLE kept (id INTEGER PRIMARY KEY, a TEXT) STRICT; CREATE TABLE created (y INTEGER NOT NULL REFERENCES kept(id), UNIQUE (y));");

        Assert.Equal(ComparisonStatus.Different, c.Status);
        var removed = Single(c, SchemaObjectType.Table, SchemaChange.Removed, "dropped");
        Assert.Equal("CREATE TABLE dropped (x)", removed.Left);
        Assert.Null(removed.Right);
        var added = Single(c, SchemaObjectType.Table, SchemaChange.Added, "created");
        Assert.Contains("1 column, 1 foreign key, 1 UNIQUE constraint", added.Description, StringComparison.Ordinal);
        Single(c, SchemaObjectType.Index, SchemaChange.Removed, "dropped_x");
        var strict = Single(c, SchemaObjectType.Table, SchemaChange.Changed, "kept", SchemaProperties.Strict);
        Assert.Equal(("no", "yes"), (strict.Left, strict.Right));
        // Columns and foreign keys of added and removed tables are part of the table, not separate differences.
        Assert.DoesNotContain(c.Differences, d => d.ObjectType is SchemaObjectType.Column or SchemaObjectType.ForeignKey);
        Assert.Equal(new DifferenceCounts(1, 2, 1), c.Counts);
    }

    [Fact]
    public void ColumnTypesNullabilityDefaultsAndGeneratedColumns()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            """
            CREATE TABLE t (
                id INTEGER PRIMARY KEY,
                total REAL,
                label TEXT NOT NULL,
                status TEXT DEFAULT 'new',
                created TEXT DEFAULT CURRENT_TIMESTAMP,
                gone BLOB,
                calc INTEGER GENERATED ALWAYS AS (id * 2) VIRTUAL,
                plain varchar ( 10 )
            );
            """,
            """
            CREATE TABLE t (
                id INTEGER PRIMARY KEY,
                total NUMERIC,
                label TEXT,
                status TEXT DEFAULT 'open',
                created TEXT,
                calc INTEGER GENERATED ALWAYS AS (id * 2) STORED,
                plain VARCHAR(10),
                fresh TEXT NOT NULL DEFAULT ''
            );
            """);

        Assert.Equal(("REAL", "NUMERIC"), Values(Single(c, SchemaObjectType.Column, SchemaChange.Changed, "total", SchemaProperties.DeclaredType)));
        Assert.Equal(("yes", "no"), Values(Single(c, SchemaObjectType.Column, SchemaChange.Changed, "label", SchemaProperties.NotNull)));
        Assert.Equal(("'new'", "'open'"), Values(Single(c, SchemaObjectType.Column, SchemaChange.Changed, "status", SchemaProperties.DefaultValue)));
        Assert.Equal(("CURRENT_TIMESTAMP", "(none)"), Values(Single(c, SchemaObjectType.Column, SchemaChange.Changed, "created", SchemaProperties.DefaultValue)));
        Assert.Equal(("generated (virtual)", "generated (stored)"), Values(Single(c, SchemaObjectType.Column, SchemaChange.Changed, "calc", SchemaProperties.Generated)));
        Assert.Equal("BLOB", Single(c, SchemaObjectType.Column, SchemaChange.Removed, "gone").Left);
        Assert.Equal("TEXT NOT NULL DEFAULT ''", Single(c, SchemaObjectType.Column, SchemaChange.Added, "fresh").Right);
        // Letter case and spacing of a declared type are not differences.
        Assert.DoesNotContain(c.Differences, d => d.Name == "plain");
        Assert.All(c.Differences.Where(d => d.ObjectType == SchemaObjectType.Column), d => Assert.Equal("t", d.Table));
    }

    [Fact]
    public void PrimaryKeysWithoutRowidAndColumnOrder()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            """
            CREATE TABLE a (x INTEGER, y INTEGER);
            CREATE TABLE b (x INTEGER PRIMARY KEY, y INTEGER);
            CREATE TABLE w (k TEXT PRIMARY KEY, v TEXT);
            CREATE TABLE o (p, q, r);
            """,
            """
            CREATE TABLE a (x INTEGER PRIMARY KEY, y INTEGER);
            CREATE TABLE b (x INTEGER, y INTEGER, PRIMARY KEY (x, y));
            CREATE TABLE w (k TEXT PRIMARY KEY, v TEXT) WITHOUT ROWID;
            CREATE TABLE o (r, p, q);
            """);

        Assert.Equal(("(none)", "(x)"), Values(Single(c, SchemaObjectType.Table, SchemaChange.Changed, "a", SchemaProperties.PrimaryKey)));
        Assert.Equal(("(x)", "(x, y)"), Values(Single(c, SchemaObjectType.Table, SchemaChange.Changed, "b", SchemaProperties.PrimaryKey)));
        Assert.Equal(("no", "yes"), Values(Single(c, SchemaObjectType.Table, SchemaChange.Changed, "w", SchemaProperties.WithoutRowid)));
        Assert.Equal(("(p, q, r)", "(r, p, q)"), Values(Single(c, SchemaObjectType.Table, SchemaChange.Changed, "o", SchemaProperties.ColumnOrder)));
    }

    [Fact]
    public void IndexesUniquePartialAndExpression()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            """
            CREATE TABLE t (a, b, c, email TEXT);
            CREATE INDEX t_a ON t(a);
            CREATE INDEX t_b ON t(b);
            CREATE INDEX t_ab ON t(a, b);
            CREATE INDEX t_partial ON t(c) WHERE c > 0;
            CREATE INDEX t_expr ON t(lower(email));
            CREATE INDEX t_gone ON t(c);
            """,
            """
            CREATE TABLE t (a, b, c, email TEXT, UNIQUE (email));
            CREATE UNIQUE INDEX t_a ON t(a);
            CREATE INDEX t_b ON t(b DESC);
            CREATE INDEX t_ab ON t(b, a);
            CREATE INDEX t_partial ON t(c) WHERE c > 10;
            CREATE INDEX t_expr ON t(upper(email));
            CREATE INDEX t_new ON t(c) WHERE c IS NOT NULL;
            """);

        Assert.Equal(("no", "yes"), Values(Single(c, SchemaObjectType.Index, SchemaChange.Changed, "t_a", SchemaProperties.Unique)));
        Assert.Equal(("b", "b DESC"), Values(Single(c, SchemaObjectType.Index, SchemaChange.Changed, "t_b", SchemaProperties.Columns)));
        Assert.Equal(("a, b", "b, a"), Values(Single(c, SchemaObjectType.Index, SchemaChange.Changed, "t_ab", SchemaProperties.Columns)));
        var partial = Single(c, SchemaObjectType.Index, SchemaChange.Changed, "t_partial", SchemaProperties.Definition);
        Assert.EndsWith("WHERE c > 0", partial.Left, StringComparison.Ordinal);
        Assert.EndsWith("WHERE c > 10", partial.Right, StringComparison.Ordinal);
        var expression = Single(c, SchemaObjectType.Index, SchemaChange.Changed, "t_expr", SchemaProperties.Definition);
        Assert.Contains("upper(email)", expression.Right, StringComparison.Ordinal);
        Single(c, SchemaObjectType.Index, SchemaChange.Removed, "t_gone");
        Assert.Contains("WHERE c IS NOT NULL", Single(c, SchemaObjectType.Index, SchemaChange.Added, "t_new").Right, StringComparison.Ordinal);
        Assert.Equal("UNIQUE constraint on t(email)", Single(c, SchemaObjectType.Index, SchemaChange.Added, "UNIQUE (email)").Right);
    }

    [Fact]
    public void ForeignKeys()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            """
            CREATE TABLE p (id INTEGER PRIMARY KEY, code TEXT UNIQUE);
            CREATE TABLE q (id INTEGER PRIMARY KEY);
            CREATE TABLE child (
                a INTEGER REFERENCES p(id),
                b TEXT REFERENCES p(code) ON DELETE CASCADE,
                c INTEGER REFERENCES p(id),
                d INTEGER
            );
            """,
            """
            CREATE TABLE p (id INTEGER PRIMARY KEY, code TEXT UNIQUE);
            CREATE TABLE q (id INTEGER PRIMARY KEY);
            CREATE TABLE child (
                a INTEGER REFERENCES p(id) ON DELETE SET NULL ON UPDATE CASCADE,
                b TEXT REFERENCES p(code) ON DELETE CASCADE,
                c INTEGER REFERENCES q(id),
                d INTEGER REFERENCES P
            );
            """);

        Assert.Equal(("NO ACTION", "SET NULL"), Values(Single(c, SchemaObjectType.ForeignKey, SchemaChange.Changed, "(a) REFERENCES p(id)", SchemaProperties.OnDelete)));
        Assert.Equal(("NO ACTION", "CASCADE"), Values(Single(c, SchemaObjectType.ForeignKey, SchemaChange.Changed, "(a) REFERENCES p(id)", SchemaProperties.OnUpdate)));
        Single(c, SchemaObjectType.ForeignKey, SchemaChange.Removed, "(c) REFERENCES p(id)");
        Single(c, SchemaObjectType.ForeignKey, SchemaChange.Added, "(c) REFERENCES q(id)");
        Assert.Equal("(d) REFERENCES P", Single(c, SchemaObjectType.ForeignKey, SchemaChange.Added, "(d) REFERENCES P").Right);
        Assert.DoesNotContain(c.Differences, d => d.Name.StartsWith("(b)", StringComparison.Ordinal));
        Assert.All(c.Differences.Where(d => d.ObjectType == SchemaObjectType.ForeignKey), d => Assert.Equal("child", d.Table));
    }

    [Fact]
    public void ViewsAndTriggersAreComparedByTheirDefinitions()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            """
            CREATE TABLE t (a, b);
            CREATE TABLE u (a);
            CREATE VIEW v_same AS SELECT a FROM t;
            CREATE VIEW v_changed AS SELECT a FROM t;
            CREATE VIEW v_gone AS SELECT b FROM t;
            CREATE TRIGGER tr_changed AFTER INSERT ON t BEGIN SELECT 1; END;
            CREATE TRIGGER tr_moved AFTER INSERT ON t BEGIN SELECT 1; END;
            CREATE TRIGGER tr_gone AFTER DELETE ON t BEGIN SELECT 1; END;
            """,
            """
            CREATE TABLE t (a, b);
            CREATE TABLE u (a);
            CREATE VIEW v_same AS SELECT a FROM t;
            CREATE VIEW v_changed AS SELECT a, b FROM t;
            CREATE VIEW v_new AS SELECT 1;
            CREATE TRIGGER tr_changed AFTER INSERT ON t BEGIN SELECT 2; END;
            CREATE TRIGGER tr_moved AFTER INSERT ON u BEGIN SELECT 1; END;
            CREATE TRIGGER tr_new BEFORE UPDATE ON t BEGIN SELECT RAISE(ABORT, 'no'); END;
            """);

        var view = Single(c, SchemaObjectType.View, SchemaChange.Changed, "v_changed", SchemaProperties.Definition);
        Assert.Equal(("CREATE VIEW v_changed AS SELECT a FROM t", "CREATE VIEW v_changed AS SELECT a, b FROM t"), Values(view));
        Single(c, SchemaObjectType.View, SchemaChange.Removed, "v_gone");
        Single(c, SchemaObjectType.View, SchemaChange.Added, "v_new");
        Single(c, SchemaObjectType.Trigger, SchemaChange.Changed, "tr_changed", SchemaProperties.Definition);
        Assert.Equal(("t", "u"), Values(Single(c, SchemaObjectType.Trigger, SchemaChange.Changed, "tr_moved", SchemaProperties.Table)));
        Single(c, SchemaObjectType.Trigger, SchemaChange.Removed, "tr_gone");
        Single(c, SchemaObjectType.Trigger, SchemaChange.Added, "tr_new");
        Assert.DoesNotContain(c.Differences, d => d.Name == "v_same");
    }

    [Fact]
    public void TableDefinitionChangesOutsideTheMetadataAreReported()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            "CREATE TABLE t (a INTEGER CHECK (a > 0), b TEXT COLLATE NOCASE, g INTEGER GENERATED ALWAYS AS (a + 1));",
            "CREATE TABLE t (a INTEGER CHECK (a >= 0), b TEXT COLLATE NOCASE, g INTEGER GENERATED ALWAYS AS (a + 1));");

        var d = Single(c, SchemaObjectType.Table, SchemaChange.Changed, "t", SchemaProperties.Definition);
        Assert.Contains("CHECK (a > 0)", d.Left, StringComparison.Ordinal);
        Assert.Contains("CHECK (a >= 0)", d.Right, StringComparison.Ordinal);
        Assert.Contains("CHECK constraint", d.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void QuotedIdentifiersKeepTheirNames()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            """"
            CREATE TABLE "order items" ("unit ""price""" REAL, "Qty" INTEGER, "Äpfel" TEXT, [select] TEXT);
            CREATE TABLE "MixedCase" (id INTEGER);
            CREATE INDEX "idx with space" ON "order items"("Qty");
            CREATE VIEW "🙂 view" AS SELECT 1;
            """",
            """"
            CREATE TABLE "order items" ("unit ""price""" NUMERIC, "qty" INTEGER, "äpfel" TEXT, [select] TEXT NOT NULL);
            CREATE TABLE "mixedcase" (id INTEGER);
            CREATE INDEX "idx with space" ON "order items"("Qty" DESC);
            CREATE VIEW "🙂 view" AS SELECT 2;
            """");

        Assert.Equal("Column \"order items\".\"unit \"\"price\"\"\": declared type changed from REAL to NUMERIC.",
            Single(c, SchemaObjectType.Column, SchemaChange.Changed, "unit \"price\"", SchemaProperties.DeclaredType).Description);
        // SQLite folds only ASCII letters: Qty and qty are the same column, Äpfel and äpfel are not.
        Assert.Equal(("Qty", "qty"), Values(Single(c, SchemaObjectType.Column, SchemaChange.Changed, "qty", SchemaProperties.Name)));
        Single(c, SchemaObjectType.Column, SchemaChange.Removed, "Äpfel");
        Single(c, SchemaObjectType.Column, SchemaChange.Added, "äpfel");
        Single(c, SchemaObjectType.Column, SchemaChange.Changed, "select", SchemaProperties.NotNull);
        Assert.Equal(("MixedCase", "mixedcase"), Values(Single(c, SchemaObjectType.Table, SchemaChange.Changed, "mixedcase", SchemaProperties.Name)));
        Assert.Equal(("Qty", "qty DESC"), Values(Single(c, SchemaObjectType.Index, SchemaChange.Changed, "idx with space", SchemaProperties.Columns)));
        Single(c, SchemaObjectType.View, SchemaChange.Changed, "🙂 view", SchemaProperties.Definition);
    }

    [Fact]
    public void VirtualTablesAreComparedByTheirCreateStatement()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            "CREATE VIRTUAL TABLE docs USING fts5(title, body); CREATE VIRTUAL TABLE same USING fts5(x);",
            "CREATE VIRTUAL TABLE docs USING fts5(title, body, tags); CREATE VIRTUAL TABLE same USING fts5(x);");

        var d = Single(c, SchemaObjectType.Table, SchemaChange.Changed, "docs", SchemaProperties.Definition);
        Assert.Equal("CREATE VIRTUAL TABLE docs USING fts5(title, body, tags)", d.Right);
        // The FTS5 shadow tables (docs_data, docs_config, ...) are ordinary tables in the file and identical here.
        Assert.Single(c.Differences);
    }

    [Fact]
    public void SwappingSidesSwapsAddedAndRemoved()
    {
        using var dir = new TempDir();
        var left = Fixtures.Create(dir.File("left.sqlite"), "CREATE TABLE a (x); CREATE TABLE b (y INTEGER);");
        var right = Fixtures.Create(dir.File("right.sqlite"), "CREATE TABLE b (y TEXT); CREATE TABLE c (z);");

        var forward = Compare(left, right);
        var backward = Compare(right, left);

        Assert.Equal(new DifferenceCounts(1, 1, 1), forward.Counts);
        Assert.Equal(forward.Counts, backward.Counts);
        Assert.Equal(SchemaChange.Removed, backward.Differences.Single(d => d.Name == "c").Change);
        Assert.Equal(("TEXT", "INTEGER"), Values(backward.Differences.Single(d => d.Name == "y")));
    }

    [Fact]
    public void DifferencesAreSortedByTypeTableAndName()
    {
        using var dir = new TempDir();
        var c = CompareSql(dir,
            "CREATE TABLE b (x); CREATE TABLE a (y); CREATE VIEW vz AS SELECT 1; CREATE INDEX ix ON b(x);",
            "CREATE TABLE B (x, z); CREATE TABLE A (y, w); CREATE VIEW va AS SELECT 1; CREATE TRIGGER t1 AFTER INSERT ON a BEGIN SELECT 1; END;");

        var keys = c.Differences.Select(d => (d.ObjectType, d.Table, d.Name, d.Change, d.Property)).ToList();
        Assert.Equal(
        [
            (SchemaObjectType.Table, (string?)null, "A", SchemaChange.Changed, (string?)SchemaProperties.Name),
            (SchemaObjectType.Table, null, "B", SchemaChange.Changed, SchemaProperties.Name),
            (SchemaObjectType.Column, "A", "w", SchemaChange.Added, null),
            (SchemaObjectType.Column, "B", "z", SchemaChange.Added, null),
            (SchemaObjectType.Index, "b", "ix", SchemaChange.Removed, null),
            (SchemaObjectType.View, null, "va", SchemaChange.Added, null),
            (SchemaObjectType.View, null, "vz", SchemaChange.Removed, null),
            (SchemaObjectType.Trigger, "a", "t1", SchemaChange.Added, null),
        ], keys);
    }

    [Fact]
    public void ComparisonIsDeterministic()
    {
        using var dir = new TempDir();
        var left = Fixtures.WithFindings(dir.File("left.sqlite"));
        var right = Fixtures.Healthy(dir.File("right.sqlite"));

        var a = Compare(left, right);
        var b = Compare(left, right);

        Assert.Equal(a.Differences, b.Differences);
        Assert.Equal(a.Summary, b.Summary);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("directory")]
    [InlineData("text")]
    [InlineData("truncated")]
    [InlineData("future-format")]
    public void UnreadableFilesAreExplainedWithoutDifferences(string kind)
    {
        using var dir = new TempDir();
        var good = Fixtures.Healthy(dir.File("good.sqlite"));
        var bad = dir.File("bad.sqlite");
        switch (kind)
        {
            case "directory":
                Directory.CreateDirectory(bad);
                break;
            case "text":
                File.WriteAllText(bad, "this is not a database, just a text file that is long enough to have a header-sized prefix in it..........");
                break;
            case "truncated":
                File.WriteAllBytes(bad, File.ReadAllBytes(good)[..50]);
                break;
            case "future-format":
                var bytes = File.ReadAllBytes(good);
                bytes[19] = 9; // file format read version
                File.WriteAllBytes(bad, bytes);
                break;
        }

        var c = Compare(good, bad);

        Assert.Equal(ComparisonStatus.Unreadable, c.Status);
        Assert.Empty(c.Differences);
        Assert.Equal(CheckStatus.Ok, c.Left.Status);
        Assert.NotEqual(CheckStatus.Ok, c.Right.Status);
        Assert.Contains("right database (bad.sqlite)", c.Summary, StringComparison.Ordinal);
        Assert.Contains(kind switch
        {
            "missing" => "does not exist",
            "directory" => "directory",
            "text" => "not a SQLite 3 database",
            "truncated" => "shorter than the 100-byte",
            _ => "read version in the header is 9",
        }, c.Right.Message, StringComparison.Ordinal);
        if (kind == "future-format")
        {
            Assert.Equal(CheckStatus.NotSupported, c.Right.Status);
        }
    }

    [Fact]
    public void MalformedSchemaIsExplained()
    {
        using var dir = new TempDir();
        var good = Fixtures.Healthy(dir.File("good.sqlite"));
        var bad = Fixtures.Create(dir.File("bad.sqlite"), """
            CREATE TABLE ok (a);
            PRAGMA writable_schema=ON;
            INSERT INTO sqlite_schema (type, name, tbl_name, rootpage, sql) VALUES ('table', 'broken', 'broken', 0, 'CREATE TABLE broken (a INTEGER ((');
            """);
        SqliteConnection.ClearAllPools();
        var before = FileFingerprint.Of(bad);

        var c = Compare(bad, good);

        Assert.Equal(ComparisonStatus.Unreadable, c.Status);
        Assert.Equal(CheckStatus.Problem, c.Left.Status);
        Assert.Contains("could not parse the schema", c.Left.Message, StringComparison.Ordinal);
        Assert.Equal(before, FileFingerprint.Of(bad));
    }

    [Fact]
    public void MalformedPagesAreReportedOrCompared()
    {
        // The damaged page belongs to an index, so the schema itself is still readable.
        using var dir = new TempDir();
        var path = Fixtures.Malformed(dir.File("malformed.sqlite"));
        var before = FileFingerprint.Of(path);

        var c = Compare(path, path);

        Assert.Contains(c.Status, new[] { ComparisonStatus.Identical, ComparisonStatus.Unreadable });
        Assert.Contains(c.Notices, n => n.Code == "SAME-FILE");
        Assert.Equal(before, FileFingerprint.Of(path));
    }

    [Fact]
    public void EmptyFileHasAnEmptySchema()
    {
        using var dir = new TempDir();
        var empty = dir.File("empty.sqlite");
        File.WriteAllBytes(empty, []);
        var c = Compare(empty, Fixtures.Create(dir.File("one.sqlite"), "CREATE TABLE t (a);"));

        Assert.Equal(ComparisonStatus.Different, c.Status);
        Assert.Contains(c.Left.Notices, n => n.Code == "EMPTY-FILE");
        Single(c, SchemaObjectType.Table, SchemaChange.Added, "t");
        Assert.Equal(0, new FileInfo(empty).Length);
    }

    [Fact]
    public void LockedDatabaseIsReportedAsLocked()
    {
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("locked.sqlite"));
        using var writer = Fixtures.OpenWritable(path);
        Fixtures.Execute(writer, "BEGIN EXCLUSIVE; INSERT INTO customers (name) VALUES ('x');");

        var c = Compare(path, path, new SchemaComparisonOptions { BusyTimeout = TimeSpan.Zero });

        Assert.Equal(ComparisonStatus.Unreadable, c.Status);
        Assert.Contains("locked", c.Left.Message, StringComparison.Ordinal);
        Fixtures.Execute(writer, "ROLLBACK;");
    }

    [Fact]
    public void WalDatabaseSchemaIncludesCommittedFramesAndIsUnchanged()
    {
        using var dir = new TempDir();
        var path = dir.File("wal.sqlite");
        using var writer = Fixtures.WalWithPendingFrames(path);
        Fixtures.Execute(writer, "CREATE TABLE only_in_wal (id INTEGER PRIMARY KEY);");
        var other = Fixtures.Create(dir.File("other.sqlite"), "CREATE TABLE events (id INTEGER PRIMARY KEY, kind TEXT, body TEXT); CREATE INDEX events_kind ON events(kind);");
        var main = FileFingerprint.Of(path);
        var wal = FileFingerprint.Of(path + "-wal");

        var c = Compare(other, path);

        Assert.Equal(ComparisonStatus.Different, c.Status);
        Assert.Equal("only_in_wal", Assert.Single(c.Differences).Name);
        Assert.Equal("wal", c.Right.JournalMode);
        Assert.Contains(c.Right.Notices, n => n.Code == "WAL-MODE" && n.Text.Contains("last transaction committed", StringComparison.Ordinal));
        Assert.Equal(main, FileFingerprint.Of(path));
        Assert.Equal(wal, FileFingerprint.Of(path + "-wal"));
    }

    [Fact]
    public void ImmutableIgnoresTheWal()
    {
        using var dir = new TempDir();
        var path = dir.File("wal.sqlite");
        using var writer = Fixtures.WalWithPendingFrames(path);
        var other = Fixtures.Create(dir.File("other.sqlite"), "CREATE TABLE x (a);");

        var c = Compare(other, path, new SchemaComparisonOptions { Immutable = true });

        // The events table exists only in the -wal file, which immutable=1 ignores.
        Assert.Equal(0, c.Right.TableCount);
        Assert.Contains(c.Right.Notices, n => n.Code == "IMMUTABLE");
        Assert.True(c.Limits.Immutable);
    }

    [Fact]
    public void CancellationIsReportedAsIncomplete()
    {
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("h.sqlite"));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var c = new SchemaComparer().Compare(path, path, cancellationToken: cancelled.Token);

        Assert.Equal(ComparisonStatus.Incomplete, c.Status);
        Assert.True(c.Cancelled);
        Assert.Empty(c.Differences);
    }

    [Fact]
    public void ObjectLimitIsReportedAsIncomplete()
    {
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("h.sqlite"));

        var c = Compare(path, path, new SchemaComparisonOptions { MaxSchemaObjects = 2 });

        Assert.Equal(ComparisonStatus.Incomplete, c.Status);
        Assert.Equal(CheckStatus.TimedOut, c.Left.Status);
        Assert.Contains("more than 2 objects", c.Left.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OptionsAreValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SchemaComparisonOptions { TimeLimit = TimeSpan.Zero }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SchemaComparisonOptions { MaxSchemaObjects = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new SchemaComparisonOptions { BusyTimeout = TimeSpan.FromHours(1) }.Validate());
        Assert.Throws<ArgumentException>(() => new SchemaComparer().Compare("", "x", cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ReaderUsesOnlyAllowlistedStatements()
    {
        Assert.True(Statements.IsAllowed(Statements.TableColumns));
        Assert.True(Statements.IsAllowed(Statements.ForeignKeyDetails));
        using var dir = new TempDir();
        var path = Fixtures.Healthy(dir.File("h.sqlite"));
        using var session = ReadOnlySession.Open(path, new InspectionOptions());
        Assert.NotEmpty(session.Query(Statements.TableColumns, CancellationToken.None, parameters: ("@name", "orders")).Rows);
        Assert.NotEmpty(session.Query(Statements.ForeignKeyDetails, CancellationToken.None, parameters: ("@name", "orders")).Rows);
        Assert.Equal(0, session.DeniedActions);
    }

    [Theory]
    [InlineData("CREATE TABLE t ( a ,  b ) ;", "CREATE TABLE t (a , b)", "CREATE TABLE t(a,b)")]
    [InlineData("SELECT 'a  --  b' -- comment\n FROM t", "SELECT 'a  --  b' FROM t", "SELECT 'a  --  b' FROM t")]
    [InlineData("SELECT \"x  y\" /* c */ , [p  q]", "SELECT \"x  y\" , [p  q]", "SELECT \"x  y\",[p  q]")]
    [InlineData("a b", "a b", "a b")]
    [InlineData("", "", "")]
    public void SqlTextNormalization(string sql, string normalized, string key)
    {
        Assert.Equal(normalized, SqlText.Normalize(sql));
        Assert.Equal(key, SqlText.ComparisonKey(sql));
    }

    [Fact]
    public void NamesFoldOnlyAsciiLetters()
    {
        Assert.Equal("abc_ä", SqlNames.Key("ABC_ä"));
        Assert.NotEqual(SqlNames.Key("Ä"), SqlNames.Key("ä"));
        Assert.Equal("plain_1", SqlNames.Display("plain_1"));
        Assert.Equal("\"two words\"", SqlNames.Display("two words"));
        Assert.Equal("\"a\"\"b\"", SqlNames.Display("a\"b"));
        Assert.Equal("\"1st\"", SqlNames.Display("1st"));
        Assert.Equal((true, true), SchemaReader.TableOptions("CREATE TABLE t(a) STRICT, WITHOUT  ROWID"));
        Assert.Equal((false, false), SchemaReader.TableOptions("CREATE TABLE t(a)"));
    }

    [Fact]
    public void CommittedDemoPairCompares()
    {
        var demo = Path.Combine(Repo.Root, "examples", "demo.sqlite");
        var next = Path.Combine(Repo.Root, "examples", "demo-next.sqlite");
        var before = (FileFingerprint.Of(demo), FileFingerprint.Of(next));

        var c = Compare(demo, next);

        Assert.Equal(ComparisonStatus.Different, c.Status);
        Single(c, SchemaObjectType.Table, SchemaChange.Added, "reservations");
        Single(c, SchemaObjectType.Table, SchemaChange.Removed, "import_staging");
        Single(c, SchemaObjectType.Index, SchemaChange.Removed, "loans_by_member");
        Assert.Equal(before, (FileFingerprint.Of(demo), FileFingerprint.Of(next)));
    }

    private static (string? Left, string? Right) Values(SchemaDifference d) => (d.Left, d.Right);
}

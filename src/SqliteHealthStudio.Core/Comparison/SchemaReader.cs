using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using SqliteHealthStudio.Core.Sql;

namespace SqliteHealthStudio.Core.Comparison;

/// <summary>
/// Reads the normalized schema of one database through <see cref="ReadOnlySession"/>: the same read-only open, hardening,
/// authorizer and statement allowlist as an inspection. Reads sqlite_schema and metadata PRAGMAs only, inside one read
/// transaction. Never queries a view, never fires a trigger (triggers and views are disabled on the connection) and never
/// reads a table row.
/// </summary>
internal sealed class SchemaReader
{
    /// <summary>PRAGMA table_list (used to tell ordinary, virtual, shadow, STRICT and WITHOUT ROWID tables apart) needs 3.37.0.</summary>
    public static readonly Version MinimumSqliteVersion = new(3, 37, 0);

    private readonly string _path;
    private readonly SchemaComparisonOptions _options;
    private readonly CancellationToken _ct;
    private readonly Stopwatch _watch = new();
    private readonly List<Notice> _notices = [];

    private SchemaReader(string path, SchemaComparisonOptions options, CancellationToken ct)
    {
        _path = path;
        _options = options;
        _ct = ct;
    }

    public static (ComparedDatabase Database, SchemaSnapshot? Schema) Read(string path, SchemaComparisonOptions options, CancellationToken ct) =>
        new SchemaReader(path, options, ct).Run();

    private (ComparedDatabase Database, SchemaSnapshot? Schema) Run()
    {
        _watch.Start();
        var fullPath = Path.GetFullPath(_path);
        var info = new FileInfo(fullPath);
        DatabaseHeader? header = null;
        string? version = null;
        string? journalMode = null;

        (ComparedDatabase, SchemaSnapshot?) Result(CheckStatus status, string message, SchemaSnapshot? schema = null) => (new ComparedDatabase
        {
            FileName = Path.GetFileName(fullPath),
            FullPath = fullPath,
            SizeBytes = info.Exists ? info.Length : 0,
            Status = status,
            Message = message,
            SqliteVersion = version,
            WrittenBySqliteVersion = header is { WriterSqliteVersionNumber: > 0 } h ? HeaderReader.FormatVersionNumber(h.WriterSqliteVersionNumber) : null,
            JournalMode = journalMode,
            TableCount = schema?.Tables.Count ?? 0,
            IndexCount = schema?.Tables.Sum(t => t.Indexes.Count) ?? 0,
            ViewCount = schema?.Views.Count ?? 0,
            TriggerCount = schema?.Triggers.Count ?? 0,
            Notices = _notices.OrderByDescending(n => n.Severity).ThenBy(n => n.Code, StringComparer.Ordinal).ToList(),
            ElapsedMs = _watch.ElapsedMilliseconds,
        }, schema);

        if (Directory.Exists(fullPath))
        {
            return Result(CheckStatus.Failed, "The path is a directory, not a database file.");
        }

        if (!info.Exists)
        {
            return Result(CheckStatus.Failed, "The file does not exist.");
        }

        switch (HeaderReader.TryRead(fullPath, out header, out var headerError))
        {
            case HeaderReader.Result.Unreadable:
                return Result(CheckStatus.Failed, "The file could not be read: " + headerError);
            case HeaderReader.Result.NotSqlite:
                return Result(CheckStatus.Failed,
                    "This is not a SQLite 3 database: the file does not start with the SQLite header. It may be encrypted " +
                    "(for example with SQLCipher), compressed, another file format, or overwritten.");
            case HeaderReader.Result.TooShort:
                return Result(CheckStatus.Failed, "The file is shorter than the 100-byte SQLite header. It is truncated or not a database.");
            case HeaderReader.Result.EmptyFile:
                _notices.Add(new Notice("EMPTY-FILE", NoticeSeverity.Info, "Empty file",
                    "The file is 0 bytes. SQLite treats an empty file as an empty database, so its schema has no objects."));
                break;
        }

        if (header is { ReadVersion: > 2 } unsupported)
        {
            return Result(CheckStatus.NotSupported,
                $"The file format read version in the header is {unsupported.ReadVersion}. SQLite 3 can read only version 1 " +
                "(rollback journal) and 2 (WAL); this file was written by a program that uses a newer or incompatible format.");
        }

        if (_ct.IsCancellationRequested)
        {
            return Result(CheckStatus.Cancelled, "Not read: the comparison was cancelled.");
        }

        ReadOnlySession session;
        try
        {
            session = ReadOnlySession.Open(fullPath, _options.ToSessionOptions());
        }
        catch (SqliteException ex)
        {
            return Result(SqliteErrors.IsCorrupt(ex) ? CheckStatus.Problem : CheckStatus.Failed, SqliteErrors.Describe(ex));
        }

        using (session)
        {
            var began = false;
            try
            {
                version = session.ScalarString(Statements.SqliteVersion, _ct);
                if (!Version.TryParse(version, out var parsed) || parsed < MinimumSqliteVersion)
                {
                    return Result(CheckStatus.NotSupported,
                        $"Schema comparison needs SQLite {MinimumSqliteVersion} or later (for PRAGMA table_list); the SQLite library in use is {version}.");
                }

                session.Query(Statements.Begin, _ct);
                began = true;
                journalMode = session.ScalarString(Statements.JournalMode, _ct);
                var schema = ReadSchema(session);
                AddNotices(header, version, journalMode);
                return Result(CheckStatus.Ok,
                    $"Read {Count(schema.Tables.Count, "table")}, {Count(schema.Tables.Sum(t => t.Indexes.Count), "index", "indexes")}, " +
                    $"{Count(schema.Views.Count, "view")} and {Count(schema.Triggers.Count, "trigger")} read-only" +
                    (_options.Immutable ? " (immutable)." : " in one read transaction."), schema);
            }
            catch (SqliteException ex) when (SqliteErrors.IsMalformedSchema(ex))
            {
                return Result(CheckStatus.Problem,
                    "SQLite could not parse the schema stored in this file. Either sqlite_schema is damaged, or it uses syntax that " +
                    $"this SQLite ({version ?? "unknown version"}) does not understand, for example from a newer SQLite version. " +
                    SqliteErrors.Describe(ex));
            }
            catch (SqliteException ex)
            {
                return Result(SqliteErrors.IsCorrupt(ex) ? CheckStatus.Problem : CheckStatus.Failed, SqliteErrors.Describe(ex));
            }
            catch (TimeLimitExceededException)
            {
                return Result(CheckStatus.TimedOut,
                    $"Reading the schema stopped at the time limit of {_options.TimeLimit.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture)} s. " +
                    "Raise the limit to compare this database.");
            }
            catch (ObjectLimitExceededException)
            {
                return Result(CheckStatus.TimedOut,
                    $"The schema has more than {Format.Number(_options.MaxSchemaObjects)} objects (the limit). Raise the limit to compare this database.");
            }
            catch (OperationCanceledException) when (_ct.IsCancellationRequested)
            {
                return Result(CheckStatus.Cancelled, "Cancelled while reading the schema.");
            }
            finally
            {
                if (began)
                {
                    try
                    {
                        session.Query(Statements.Rollback, CancellationToken.None);
                    }
                    catch (SqliteException)
                    {
                        // The transaction ends when the connection closes anyway.
                    }
                }
            }
        }
    }

    private void AddNotices(DatabaseHeader? header, string version, string journalMode)
    {
        if (_options.Immutable)
        {
            _notices.Add(new Notice("IMMUTABLE", NoticeSeverity.Warning, "Opened as immutable",
                "The database was opened with immutable=1: SQLite took no locks and ignored the -wal and -shm files. Schema changes " +
                "that exist only in a -wal file are not included, and the result is only correct if nothing was changing the file."));
        }
        else if (string.Equals(journalMode, "wal", StringComparison.OrdinalIgnoreCase) || header?.IsWalMode == true)
        {
            _notices.Add(new Notice("WAL-MODE", NoticeSeverity.Info, "Write-ahead log (WAL) mode",
                "The schema was read from the main file and the -wal file together, in one read transaction. It reflects the last " +
                "transaction committed before the read started, as visible to a read-only reader; schema changes that were still " +
                "uncommitted or were committed later are not included. Nothing was checkpointed. Even a read-only connection may " +
                "create empty -wal and -shm files next to a WAL database; the main file and the -wal content are not modified."));
        }

        if (header is { WriterSqliteVersionNumber: > 0 } h && h.WriterSqliteVersionNumber > VersionNumber(version))
        {
            _notices.Add(new Notice("NEWER-WRITER", NoticeSeverity.Info, "Written by a newer SQLite",
                $"The file was last written by SQLite {HeaderReader.FormatVersionNumber(h.WriterSqliteVersionNumber)}, newer than the " +
                $"SQLite {version} used to read it. Its schema was read completely; metadata that only newer versions record " +
                "would not be visible."));
        }
    }

    private SchemaSnapshot ReadSchema(ReadOnlySession session)
    {
        var objects = Query(session, Statements.SchemaObjects, _options.MaxSchemaObjects);
        if (objects.Truncated)
        {
            throw new ObjectLimitExceededException();
        }

        var rows = objects.Rows.Select(r => (Type: Text(r[0]), Name: Text(r[1]), Table: Text(r[2]), Sql: r[3] as string))
            .Where(r => !IsInternal(r.Name))
            .ToList();
        var indexSql = rows.Where(r => r.Type == "index")
            .GroupBy(r => SqlNames.Key(r.Name), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Sql, StringComparer.Ordinal);

        Dictionary<string, (string Type, bool WithoutRowid, bool Strict)>? tableList = null;
        try
        {
            tableList = Query(session, Statements.TableList, _options.MaxSchemaObjects * 2).Rows
                .Where(r => Text(r[0]) == "main")
                .GroupBy(r => SqlNames.Key(Text(r[1])), StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (Text(g.First()[2]), Int(g.First()[4]) == 1, Int(g.First()[5]) == 1), StringComparer.Ordinal);
        }
        catch (SqliteException ex) when (!SqliteErrors.IsLocked(ex) && !SqliteErrors.IsCorrupt(ex))
        {
            // PRAGMA table_list fails on a virtual table whose module is missing; fall back to the CREATE statements.
        }

        var tables = new List<SchemaTable>();
        foreach (var row in rows.Where(r => r.Type == "table").OrderBy(r => r.Name, SqlNames.Comparer))
        {
            _ct.ThrowIfCancellationRequested();
            if (tableList is not null && tableList.TryGetValue(SqlNames.Key(row.Name), out var listed) && listed.Type == "shadow")
            {
                // Shadow tables store a virtual table's data (FTS5 _data, _idx, ...); their layout follows from the CREATE VIRTUAL TABLE.
                continue;
            }

            tables.Add(ReadTable(session, row.Name, row.Sql, tableList, indexSql));
        }

        return new SchemaSnapshot
        {
            Tables = tables,
            Views = rows.Where(r => r.Type == "view")
                .OrderBy(r => r.Name, SqlNames.Comparer)
                .Select(r => new SchemaView(r.Name, SqlText.Normalize(r.Sql)))
                .ToList(),
            Triggers = rows.Where(r => r.Type == "trigger")
                .OrderBy(r => r.Name, SqlNames.Comparer)
                .Select(r => new SchemaTrigger(r.Name, r.Table, SqlText.Normalize(r.Sql)))
                .ToList(),
        };
    }

    private SchemaTable ReadTable(
        ReadOnlySession session, string name, string? sql, Dictionary<string, (string Type, bool WithoutRowid, bool Strict)>? tableList,
        Dictionary<string, string?> indexSql)
    {
        var normalized = SqlText.Normalize(sql);
        TableKind kind;
        bool withoutRowid, strict;
        if (tableList is not null && tableList.TryGetValue(SqlNames.Key(name), out var entry))
        {
            kind = entry.Type switch
            {
                "virtual" => TableKind.Virtual,
                "shadow" => TableKind.Shadow,
                _ => TableKind.Table,
            };
            (withoutRowid, strict) = (entry.WithoutRowid, entry.Strict);
        }
        else
        {
            kind = normalized.StartsWith("CREATE VIRTUAL TABLE", StringComparison.OrdinalIgnoreCase) ? TableKind.Virtual : TableKind.Table;
            (withoutRowid, strict) = kind == TableKind.Virtual ? (false, false) : TableOptions(normalized);
        }

        if (kind == TableKind.Virtual)
        {
            // Column metadata of a virtual table comes from its module, not from the file; compare the CREATE statement only.
            return new SchemaTable
            {
                Name = name,
                Kind = kind,
                WithoutRowid = false,
                Strict = false,
                Columns = [],
                PrimaryKey = [],
                Indexes = [],
                ForeignKeys = [],
                Sql = normalized,
            };
        }

        var columns = Query(session, Statements.TableColumns, int.MaxValue, ("@name", name)).Rows
            .Select(c => new SchemaColumn
            {
                Position = Int(c[0]),
                Name = Text(c[1]),
                DeclaredType = Text(c[2]),
                NotNull = Int(c[3]) == 1,
                DefaultValue = c[4] is null ? null : SqlText.Normalize(Text(c[4])),
                PrimaryKeyPosition = Int(c[5]),
                Generated = Int(c[6]) switch
                {
                    2 => ColumnGeneration.Virtual,
                    3 => ColumnGeneration.Stored,
                    _ => ColumnGeneration.None,
                },
            })
            .OrderBy(c => c.Position)
            .ToList();

        var indexes = new List<SchemaIndex>();
        foreach (var ix in Query(session, Statements.IndexList, int.MaxValue, ("@name", name)).Rows)
        {
            var origin = Text(ix[3]);
            if (origin == "pk")
            {
                // The primary key is compared as a table property.
                continue;
            }

            var indexName = Text(ix[1]);
            var keyColumns = Query(session, Statements.IndexXInfo, int.MaxValue, ("@name", indexName)).Rows
                .Where(c => Int(c[5]) == 1)
                .OrderBy(c => Int(c[0]))
                .Select(c => new IndexColumn(
                    Int(c[1]) switch
                    {
                        -2 => IndexColumn.ExpressionMarker,
                        -1 => IndexColumn.RowidMarker,
                        _ => Text(c[2]),
                    },
                    Int(c[3]) == 1,
                    c[4] as string ?? "BINARY"))
                .ToList();
            indexes.Add(new SchemaIndex
            {
                Name = indexName,
                Table = name,
                Unique = Int(ix[2]) == 1,
                Origin = origin,
                Partial = Int(ix[4]) == 1,
                Columns = keyColumns,
                Sql = origin == "c" && indexSql.TryGetValue(SqlNames.Key(indexName), out var text) && text is not null ? SqlText.Normalize(text) : null,
            });
        }

        var foreignKeys = Query(session, Statements.ForeignKeyDetails, int.MaxValue, ("@name", name)).Rows
            .GroupBy(r => Int(r[0]))
            .Select(g =>
            {
                var parts = g.OrderBy(r => Int(r[1])).ToList();
                return new SchemaForeignKey
                {
                    Columns = parts.Select(r => Text(r[3])).ToList(),
                    ParentTable = Text(parts[0][2]),
                    ParentColumns = parts.All(r => r[4] is string) ? parts.Select(r => Text(r[4])).ToList() : [],
                    OnUpdate = Text(parts[0][5]),
                    OnDelete = Text(parts[0][6]),
                    Match = Text(parts[0][7]),
                };
            })
            .OrderBy(f => f.DisplayName, SqlNames.Comparer)
            .ThenBy(f => f.Describe(), StringComparer.Ordinal)
            .ToList();

        return new SchemaTable
        {
            Name = name,
            Kind = kind,
            WithoutRowid = withoutRowid,
            Strict = strict,
            Columns = columns,
            PrimaryKey = columns.Where(c => c.PrimaryKeyPosition > 0).OrderBy(c => c.PrimaryKeyPosition).Select(c => c.Name).ToList(),
            Indexes = indexes.OrderBy(i => i.DisplayName, SqlNames.Comparer).ToList(),
            ForeignKeys = foreignKeys,
            Sql = normalized,
        };
    }

    /// <summary>WITHOUT ROWID and STRICT from the table options after the closing parenthesis (fallback when table_list fails).</summary>
    internal static (bool WithoutRowid, bool Strict) TableOptions(string normalizedSql)
    {
        var close = normalizedSql.LastIndexOf(')');
        if (close < 0)
        {
            return (false, false);
        }

        var options = normalizedSql[(close + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(o => string.Join(' ', o.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant())
            .ToList();
        return (options.Contains("WITHOUT ROWID"), options.Contains("STRICT"));
    }

    private QueryResult Query(ReadOnlySession session, string sql, int maxRows, params (string Name, object Value)[] parameters)
    {
        var remaining = _options.TimeLimit - _watch.Elapsed;
        if (remaining <= TimeSpan.Zero)
        {
            throw new TimeLimitExceededException(_options.TimeLimit);
        }

        return session.Query(sql, _ct, remaining, maxRows, parameters);
    }

    private static bool IsInternal(string name) => name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase);

    private static long VersionNumber(string version) =>
        Version.TryParse(version, out var v) ? v.Major * 1_000_000L + v.Minor * 1000L + Math.Max(0, v.Build) : 0;

    private static string Count(int n, string singular, string? plural = null) =>
        n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? singular : plural ?? singular + "s");

    private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    private static int Int(object? value) => value is null ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private sealed class ObjectLimitExceededException : Exception;
}

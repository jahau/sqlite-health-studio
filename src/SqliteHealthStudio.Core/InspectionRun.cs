using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using SqliteHealthStudio.Core.Sql;

namespace SqliteHealthStudio.Core;

/// <summary>One inspection of one file. Every check is wrapped so that a failure becomes a section status, not an exception.</summary>
internal sealed class InspectionRun
{
    private const int TotalSteps = 8;
    private const string NotOpened = "Not run: the database could not be opened.";
    private const string CancelledBefore = "Not run: the inspection was cancelled.";

    private readonly string _path;
    private readonly InspectionOptions _options;
    private readonly IProgress<InspectionProgress>? _progress;
    private readonly CancellationToken _ct;
    private readonly TimeProvider _time;
    private readonly List<Notice> _notices = [];
    private readonly Stopwatch _total = Stopwatch.StartNew();
    private readonly List<ForeignKeyDefinition> _foreignKeys = [];
    private bool _cancelled;

    public InspectionRun(string path, InspectionOptions options, IProgress<InspectionProgress>? progress, CancellationToken ct, TimeProvider time)
    {
        _path = path;
        _options = options;
        _progress = progress;
        _ct = ct;
        _time = time;
    }

    public InspectionReport Run()
    {
        var inspectedAt = _time.GetUtcNow();
        Step(1, "Reading the file header");
        var fullPath = Path.GetFullPath(_path);
        var file = DescribeFile(fullPath);
        if (Directory.Exists(fullPath))
        {
            return Unreadable(inspectedAt, file, null, "The path is a directory, not a database file.");
        }

        if (!File.Exists(fullPath))
        {
            return Unreadable(inspectedAt, file, null, "The file does not exist.");
        }

        DatabaseHeader? header;
        switch (HeaderReader.TryRead(fullPath, out header, out var headerError))
        {
            case HeaderReader.Result.Unreadable:
                return Unreadable(inspectedAt, file, null, "The file could not be read: " + headerError);
            case HeaderReader.Result.NotSqlite:
                return Unreadable(inspectedAt, file, null,
                    "This is not a SQLite 3 database: the file does not start with the SQLite header. It may be encrypted " +
                    "(for example with SQLCipher), compressed, another file format, or overwritten.");
            case HeaderReader.Result.TooShort:
                return Unreadable(inspectedAt, file, null,
                    "The file is shorter than the 100-byte SQLite header. It is truncated or not a database.");
            case HeaderReader.Result.EmptyFile:
                _notices.Add(new Notice("EMPTY-FILE", NoticeSeverity.Info, "Empty file",
                    "The file is 0 bytes. SQLite treats an empty file as an empty database with no tables, so there is little to check."));
                break;
        }

        AddFileNotices(file, header);
        if (_ct.IsCancellationRequested)
        {
            _cancelled = true;
            return Unreadable(inspectedAt, file, header, CancelledBefore, CheckStatus.Cancelled);
        }

        Step(2, "Opening read-only");
        var openWatch = Stopwatch.StartNew();
        ReadOnlySession session;
        try
        {
            session = ReadOnlySession.Open(fullPath, _options);
        }
        catch (SqliteException ex)
        {
            return Unreadable(inspectedAt, file, header, SqliteErrors.Describe(ex));
        }

        using (session)
        {
            SqliteEngine engine;
            DatabaseSettings settings;
            try
            {
                engine = ReadEngine(session);
                if (_options.ConsistentSnapshot)
                {
                    session.Query(Statements.Begin, _ct);
                }

                settings = ReadSettings(session);
            }
            catch (SqliteException ex)
            {
                return Unreadable(inspectedAt, file, header, SqliteErrors.Describe(ex));
            }
            catch (OperationCanceledException) when (_ct.IsCancellationRequested)
            {
                _cancelled = true;
                return Unreadable(inspectedAt, file, header, CancelledBefore, CheckStatus.Cancelled);
            }

            var open = new SectionResult(CheckStatus.Ok,
                (_options.Immutable ? "Opened read-only as immutable" : "Opened read-only") +
                " (mode=ro, query_only, extension loading disabled, statement allowlist)" +
                (_options.ConsistentSnapshot ? " in one read transaction." : "."),
                openWatch.ElapsedMilliseconds);
            AddModeNotices(header, settings);

            Step(3, "Reading the schema");
            var schema = ReadSchema(session);

            Step(4, "Counting rows");
            schema = CountRows(session, schema);

            Step(5, _options.IntegrityCheck == IntegrityCheckMode.Quick ? "Running quick_check" : "Running integrity_check");
            var integrity = CheckIntegrity(session);

            Step(6, "Checking foreign keys");
            var foreignKeys = CheckForeignKeys(session, schema);

            Step(7, "Measuring pages and sizes");
            var storage = MeasureStorage(session, settings, engine, schema, file);
            schema = ApplySizes(schema, storage.Breakdown);

            Step(8, "Analysing indexes and keys");
            var observations = schema.Status is CheckStatus.Ok or CheckStatus.Info or CheckStatus.Warning
                ? IndexAnalyzer.Analyze(schema, foreignKeys, storage)
                : [];

            if (_options.ConsistentSnapshot)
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

            return Finish(inspectedAt, file, engine, header, settings, open, integrity, schema, foreignKeys, storage, observations);
        }
    }

    private void Step(int step, string message) => _progress?.Report(new InspectionProgress(step, TotalSteps, message));

    private static DatabaseFile DescribeFile(string fullPath)
    {
        static SideFile Side(string path, string suffix)
        {
            var info = new FileInfo(path + suffix);
            return new SideFile(suffix, info.Exists, info.Exists ? info.Length : 0);
        }

        var main = new FileInfo(fullPath);
        return new DatabaseFile
        {
            FileName = Path.GetFileName(fullPath),
            FullPath = fullPath,
            SizeBytes = main.Exists ? main.Length : 0,
            Wal = Side(fullPath, "-wal"),
            Shm = Side(fullPath, "-shm"),
            Journal = Side(fullPath, "-journal"),
        };
    }

    private void AddFileNotices(DatabaseFile file, DatabaseHeader? header)
    {
        if (file.Journal.Exists && file.Journal.SizeBytes > 0)
        {
            _notices.Add(new Notice("ROLLBACK-JOURNAL", NoticeSeverity.Warning, "Rollback journal present",
                $"A -journal file of {Format.Bytes(file.Journal.SizeBytes)} exists next to the database. Either a writer is in the " +
                "middle of a transaction, or one stopped without finishing (a hot journal). A hot journal must be rolled back by a " +
                "connection with write access before the database is consistent. This tool never does that."));
        }

        if (_options.Immutable)
        {
            _notices.Add(new Notice("IMMUTABLE", NoticeSeverity.Warning, "Opened as immutable",
                "The database was opened with immutable=1: SQLite takes no locks and ignores the -wal and -shm files. Results are " +
                "only correct if nothing can change the file, and any transactions still in a -wal file are not seen."));
        }

        if (header is { PageCountValid: true } h && file.SizeBytes > 0 && (long)h.PageCount * h.PageSize != file.SizeBytes && !h.IsWalMode)
        {
            _notices.Add(new Notice("SIZE-MISMATCH", NoticeSeverity.Warning, "File size does not match the header",
                $"The header says the database has {Format.Number(h.PageCount)} pages of {Format.Number(h.PageSize)} bytes " +
                $"({Format.Bytes((long)h.PageCount * h.PageSize)}), but the file is {Format.Bytes(file.SizeBytes)}. " +
                "The file may have been truncated, extended or copied while it was being written."));
        }
    }

    private void AddModeNotices(DatabaseHeader? header, DatabaseSettings settings)
    {
        var wal = string.Equals(settings.JournalMode, "wal", StringComparison.OrdinalIgnoreCase) || header?.IsWalMode == true;
        if (wal)
        {
            _notices.Add(new Notice("WAL-MODE", NoticeSeverity.Info, "Write-ahead log (WAL) mode",
                "Recently committed transactions can live in the -wal file until a checkpoint copies them into the main file. " +
                "This inspection reads the main file and the -wal file together, so it sees every committed transaction, and it " +
                "never checkpoints (checkpoint-on-close is disabled). Copying only the main file of a WAL database can lose those " +
                "transactions. Even a read-only connection needs the -shm file: SQLite may create the -wal and -shm files next to " +
                "the database and updates the shared-memory index in -shm. The main file and the -wal content are not modified."));
        }

        _notices.Add(_options.ConsistentSnapshot
            ? new Notice("SNAPSHOT", NoticeSeverity.Info, "Consistent snapshot",
                "All checks ran inside one read transaction, so they describe the same committed state even if other processes " +
                "wrote to the database meanwhile; later writes are not included. " +
                (wal
                    ? "In WAL mode writers were not blocked, but checkpoints could not move past this snapshot until the inspection ended."
                    : "In rollback-journal mode this read lock made writers wait until the inspection ended."))
            : new Notice("NO-SNAPSHOT", NoticeSeverity.Warning, "No shared snapshot",
                "Each check ran in its own read transaction. If another process wrote to the database during the inspection, " +
                "sections can describe different states (for example row counts from before a write and an integrity check from after it)."));
    }

    private static SqliteEngine ReadEngine(ReadOnlySession session)
    {
        var version = session.ScalarString(Statements.SqliteVersion, CancellationToken.None);
        var options = session.Query(Statements.CompileOptions, CancellationToken.None, maxRows: 1000).Rows
            .Select(r => Convert.ToString(r[0], CultureInfo.InvariantCulture) ?? "")
            .ToList();
        string[] relevant = ["ENABLE_DBSTAT_VTAB", "OMIT_LOAD_EXTENSION", "DEFAULT_FOREIGN_KEYS", "ENABLE_FTS", "ENABLE_RTREE", "ENABLE_STAT4"];
        var dbstat = options.Contains("ENABLE_DBSTAT_VTAB", StringComparer.Ordinal);
        if (!dbstat)
        {
            // compile_options is authoritative for standard builds; the probe catches builds that register dbstat otherwise.
            try
            {
                session.Query(Statements.DbstatProbe, CancellationToken.None, maxRows: 1);
                dbstat = true;
            }
            catch (SqliteException)
            {
            }
        }

        return new SqliteEngine
        {
            Version = version,
            DbstatAvailable = dbstat,
            ExtensionLoadingDisabled = true,
            RelevantCompileOptions = options
                .Where(o => relevant.Any(r => o.StartsWith(r, StringComparison.Ordinal)))
                .Order(StringComparer.Ordinal)
                .ToList(),
        };
    }

    private DatabaseSettings ReadSettings(ReadOnlySession session) => new()
    {
        // page_count reads the database, so it is the statement that waits for (or reports) another process's lock.
        PageCount = session.ScalarInt64(Statements.PageCount, _ct),
        PageSize = session.ScalarInt64(Statements.PageSize, _ct),
        FreelistCount = session.ScalarInt64(Statements.FreelistCount, _ct),
        JournalMode = session.ScalarString(Statements.JournalMode, _ct),
        AutoVacuum = session.ScalarInt64(Statements.AutoVacuum, _ct) switch
        {
            0 => "none",
            1 => "full",
            2 => "incremental",
            var v => v.ToString(CultureInfo.InvariantCulture),
        },
        Encoding = session.ScalarString(Statements.Encoding, _ct),
        UserVersion = session.ScalarInt64(Statements.UserVersion, _ct),
        ApplicationId = session.ScalarInt64(Statements.ApplicationId, _ct),
        SchemaVersion = session.ScalarInt64(Statements.SchemaVersion, _ct),
    };

    private SchemaResult ReadSchema(ReadOnlySession session)
    {
        var watch = Stopwatch.StartNew();
        SchemaResult Fallback(CheckStatus status, string message) => new()
        {
            Status = status,
            Message = message,
            Tables = [],
            Indexes = [],
            ViewCount = 0,
            TriggerCount = 0,
            HasPlannerStatistics = false,
            ElapsedMs = watch.ElapsedMilliseconds,
        };

        return Guard(() =>
        {
            var objects = session.Query(Statements.SchemaObjects, _ct, maxRows: _options.MaxSchemaObjects);
            var rows = objects.Rows.Select(r => (
                Type: Text(r[0]), Name: Text(r[1]), Table: Text(r[2]), Sql: r[3] as string)).ToList();
            var indexSql = rows.Where(r => r.Type == "index").ToDictionary(r => r.Name, r => r.Sql, StringComparer.OrdinalIgnoreCase);

            Dictionary<string, (string Type, bool WithoutRowid, bool Strict)>? tableList = null;
            try
            {
                tableList = session.Query(Statements.TableList, _ct, maxRows: _options.MaxSchemaObjects * 2).Rows
                    .Where(r => Text(r[0]) == "main")
                    .GroupBy(r => Text(r[1]), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => (Text(g.First()[2]), Int(g.First()[4]) == 1, Int(g.First()[5]) == 1), StringComparer.OrdinalIgnoreCase);
            }
            catch (SqliteException)
            {
                // PRAGMA table_list can fail on a virtual table whose module is missing; fall back to the CREATE statements.
            }

            var tables = new List<TableInfo>();
            var indexes = new List<IndexInfo>();
            var tableErrors = 0;
            foreach (var row in rows.Where(r => r.Type == "table").OrderBy(r => r.Name, StringComparer.Ordinal))
            {
                _ct.ThrowIfCancellationRequested();
                var (kind, withoutRowid, strict) = Classify(row.Name, row.Sql, tableList);
                try
                {
                    var (table, tableIndexes, fks) = ReadTable(session, row.Name, kind, withoutRowid, strict, indexSql);
                    tables.Add(table);
                    indexes.AddRange(tableIndexes);
                    _foreignKeys.AddRange(fks);
                }
                catch (SqliteException ex)
                {
                    tableErrors++;
                    tables.Add(new TableInfo
                    {
                        Name = row.Name,
                        Kind = kind,
                        WithoutRowid = withoutRowid,
                        Strict = strict,
                        PrimaryKey = [],
                        HasRowidAlias = false,
                        RowCountState = RowCountState.NotApplicable,
                        IndexCount = 0,
                        ForeignKeyCount = 0,
                        Error = SqliteErrors.Describe(ex),
                    });
                }
            }

            var views = rows.Count(r => r.Type == "view");
            var triggers = rows.Count(r => r.Type == "trigger");
            var userTables = tables.Count(t => t.Kind == TableKind.Table);
            var message = $"{userTables} table(s), {indexes.Count} index(es), {views} view(s), {triggers} trigger(s).";
            var status = CheckStatus.Ok;
            if (objects.Truncated)
            {
                status = CheckStatus.Warning;
                message += $" Stopped after {Format.Number(_options.MaxSchemaObjects)} schema objects (limit).";
            }

            if (tableErrors > 0)
            {
                status = CheckStatus.Warning;
                message += $" Details of {tableErrors} table(s) could not be read.";
            }

            return new SchemaResult
            {
                Status = status,
                Message = message,
                Tables = tables,
                Indexes = indexes.OrderBy(i => i.Table, StringComparer.Ordinal).ThenBy(i => i.Name, StringComparer.Ordinal).ToList(),
                ViewCount = views,
                TriggerCount = triggers,
                HasPlannerStatistics = rows.Any(r => r.Type == "table" && string.Equals(r.Name, "sqlite_stat1", StringComparison.OrdinalIgnoreCase)),
                ElapsedMs = watch.ElapsedMilliseconds,
            };
        }, Fallback);
    }

    private static (TableKind Kind, bool WithoutRowid, bool Strict) Classify(
        string name, string? sql, Dictionary<string, (string Type, bool WithoutRowid, bool Strict)>? tableList)
    {
        var isInternal = name.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase);
        if (tableList is not null && tableList.TryGetValue(name, out var entry))
        {
            var kind = entry.Type switch
            {
                "virtual" => TableKind.Virtual,
                "shadow" => TableKind.Shadow,
                _ => isInternal ? TableKind.Internal : TableKind.Table,
            };
            return (kind, entry.WithoutRowid, entry.Strict);
        }

        var text = sql ?? "";
        if (text.StartsWith("CREATE VIRTUAL TABLE", StringComparison.OrdinalIgnoreCase))
        {
            return (TableKind.Virtual, false, false);
        }

        return (isInternal ? TableKind.Internal : TableKind.Table,
            text.TrimEnd().TrimEnd(';').TrimEnd().EndsWith("WITHOUT ROWID", StringComparison.OrdinalIgnoreCase), false);
    }

    private (TableInfo Table, List<IndexInfo> Indexes, List<ForeignKeyDefinition> ForeignKeys) ReadTable(
        ReadOnlySession session, string name, TableKind kind, bool withoutRowid, bool strict, Dictionary<string, string?> indexSql)
    {
        var columns = session.Query(Statements.TableXInfo, _ct, maxRows: 100_000, parameters: ("@name", name)).Rows;
        var visible = columns.Count(c => Int(c[5]) != 1);
        var pk = columns.Where(c => Int(c[4]) > 0).OrderBy(c => Int(c[4])).ToList();
        var pkNames = pk.Select(c => Text(c[1])).ToList();
        var rowidAlias = !withoutRowid && kind != TableKind.Virtual && pk.Count == 1 &&
                         string.Equals(Text(pk[0][2]).Trim(), "INTEGER", StringComparison.OrdinalIgnoreCase);

        var indexes = new List<IndexInfo>();
        var fks = new List<ForeignKeyDefinition>();
        if (kind != TableKind.Virtual)
        {
            foreach (var ix in session.Query(Statements.IndexList, _ct, maxRows: 100_000, parameters: ("@name", name)).Rows)
            {
                var indexName = Text(ix[1]);
                var keyColumns = session.Query(Statements.IndexXInfo, _ct, maxRows: 100_000, parameters: ("@name", indexName)).Rows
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
                indexes.Add(new IndexInfo
                {
                    Name = indexName,
                    Table = name,
                    Unique = Int(ix[2]) == 1,
                    Origin = Text(ix[3]),
                    Partial = Int(ix[4]) == 1,
                    Columns = keyColumns,
                    Sql = indexSql.GetValueOrDefault(indexName),
                });
            }

            fks = session.Query(Statements.ForeignKeyList, _ct, maxRows: 100_000, parameters: ("@name", name)).Rows
                .GroupBy(r => Int(r[0]))
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var parts = g.OrderBy(r => Int(r[1])).ToList();
                    return new ForeignKeyDefinition
                    {
                        Table = name,
                        Id = g.Key,
                        ParentTable = Text(parts[0][2]),
                        ChildColumns = parts.Select(r => Text(r[3])).ToList(),
                        ParentColumns = parts.All(r => r[4] is string) ? parts.Select(r => Text(r[4])).ToList() : [],
                        OnUpdate = Text(parts[0][5]),
                        OnDelete = Text(parts[0][6]),
                    };
                })
                .ToList();
        }

        var table = new TableInfo
        {
            Name = name,
            Kind = kind,
            WithoutRowid = withoutRowid,
            Strict = strict,
            ColumnCount = visible,
            PrimaryKey = pkNames,
            HasRowidAlias = rowidAlias,
            RowCountState = RowCountState.NotRequested,
            IndexCount = indexes.Count,
            ForeignKeyCount = fks.Count,
        };
        return (table, indexes, fks);
    }

    private SchemaResult CountRows(ReadOnlySession session, SchemaResult schema)
    {
        if (schema.Tables.Count == 0)
        {
            return schema;
        }

        if (!_options.CountRows)
        {
            return schema with
            {
                Tables = schema.Tables.Select(t => t with
                {
                    RowCountState = t.Kind == TableKind.Virtual ? RowCountState.NotApplicable : RowCountState.NotRequested,
                }).ToList(),
            };
        }

        var watch = Stopwatch.StartNew();
        var stop = (RowCountState?)null;
        var updated = new List<TableInfo>();
        foreach (var table in schema.Tables)
        {
            if (table.Kind == TableKind.Virtual || table.Error is not null)
            {
                updated.Add(table with { RowCountState = RowCountState.NotApplicable });
                continue;
            }

            if (stop is null && _ct.IsCancellationRequested)
            {
                stop = RowCountState.Cancelled;
                _cancelled = true;
            }

            var remaining = _options.RowCountTimeLimit - watch.Elapsed;
            if (stop is null && remaining <= TimeSpan.Zero)
            {
                stop = RowCountState.TimedOut;
            }

            if (stop is { } state)
            {
                updated.Add(table with { RowCountState = state });
                continue;
            }

            try
            {
                var count = Convert.ToInt64(session.Query(Statements.CountRows(table.Name), _ct, remaining, maxRows: 1).Rows[0][0], CultureInfo.InvariantCulture);
                updated.Add(table with { RowCount = count, RowCountState = RowCountState.Counted });
            }
            catch (TimeLimitExceededException)
            {
                stop = RowCountState.TimedOut;
                updated.Add(table with { RowCountState = RowCountState.TimedOut });
            }
            catch (OperationCanceledException) when (_ct.IsCancellationRequested)
            {
                stop = RowCountState.Cancelled;
                _cancelled = true;
                updated.Add(table with { RowCountState = RowCountState.Cancelled });
            }
            catch (SqliteException ex)
            {
                updated.Add(table with { RowCountState = RowCountState.Failed, Error = SqliteErrors.Describe(ex) });
            }
        }

        var result = schema with { Tables = updated };
        if (stop == RowCountState.TimedOut)
        {
            result = result with
            {
                Status = CheckStatus.TimedOut,
                Message = result.Message + $" Row counting stopped at the time limit of {_options.RowCountTimeLimit.TotalSeconds:0.#} s.",
            };
        }
        else if (stop == RowCountState.Cancelled)
        {
            result = result with { Status = CheckStatus.Cancelled, Message = result.Message + " Row counting was cancelled." };
        }

        return result;
    }

    private IntegrityResult CheckIntegrity(ReadOnlySession session)
    {
        var mode = _options.IntegrityCheck;
        var max = _options.MaxIntegrityErrors;
        IntegrityResult Result(CheckStatus status, string message, IReadOnlyList<string>? messages = null, bool truncated = false, long elapsed = 0) => new()
        {
            Mode = mode,
            Status = status,
            Message = message,
            MaxErrors = max,
            Messages = messages ?? [],
            Truncated = truncated,
            ElapsedMs = elapsed,
        };

        if (mode == IntegrityCheckMode.Skip)
        {
            return Result(CheckStatus.Skipped, "Turned off in the options.");
        }

        var name = mode == IntegrityCheckMode.Full ? "integrity_check" : "quick_check";
        var watch = Stopwatch.StartNew();
        return Guard(() =>
        {
            var sql = mode == IntegrityCheckMode.Full ? Statements.IntegrityCheck(max) : Statements.QuickCheck(max);
            QueryResult rows;
            try
            {
                rows = session.Query(sql, _ct, _options.IntegrityTimeLimit, maxRows: max + 1);
            }
            catch (SqliteException ex) when (SqliteErrors.IsCorrupt(ex))
            {
                return Result(CheckStatus.Problem,
                    $"{name} could not finish because the file is malformed. " + SqliteErrors.Describe(ex),
                    [$"{name} stopped with SQLite error {ex.SqliteExtendedErrorCode}: {ex.Message}"], elapsed: watch.ElapsedMilliseconds);
            }

            var messages = rows.Rows.Select(r => Text(r[0])).Take(max).ToList();
            if (messages is ["ok"])
            {
                return Result(CheckStatus.Ok, $"{name} found no errors.", elapsed: watch.ElapsedMilliseconds);
            }

            var truncated = messages.Count >= max;
            return Result(CheckStatus.Problem,
                $"{name} reported {messages.Count} error(s)" + (truncated ? $", the maximum requested; there may be more." : "."),
                messages, truncated, watch.ElapsedMilliseconds);
        }, (status, message) => Result(status, message, elapsed: watch.ElapsedMilliseconds));
    }

    private ForeignKeyResult CheckForeignKeys(ReadOnlySession session, SchemaResult schema)
    {
        var watch = Stopwatch.StartNew();
        var definitions = _foreignKeys
            .OrderBy(f => f.Table, StringComparer.Ordinal).ThenBy(f => f.Id)
            .ToList();
        ForeignKeyResult Result(CheckStatus status, string message, List<ForeignKeyViolationGroup>? violations = null, List<ForeignKeyDefinitionError>? errors = null) => new()
        {
            Status = status,
            Message = message,
            Definitions = definitions,
            Violations = violations ?? [],
            DefinitionErrors = errors ?? [],
            MaxViolationsPerTable = _options.MaxForeignKeyViolationsPerTable,
            ElapsedMs = watch.ElapsedMilliseconds,
        };

        if (schema.Tables.Count == 0 && schema.Status is not (CheckStatus.Ok or CheckStatus.Info or CheckStatus.Warning))
        {
            return Result(_ct.IsCancellationRequested ? CheckStatus.Cancelled : CheckStatus.Skipped,
                _ct.IsCancellationRequested ? CancelledBefore : "Not run: the schema could not be read.");
        }

        if (definitions.Count == 0)
        {
            return Result(CheckStatus.Ok, "No foreign keys are defined.");
        }

        _notices.Add(new Notice("FK-ENFORCEMENT", NoticeSeverity.Info, "Foreign key enforcement is per connection",
            "SQLite enforces foreign keys per connection (PRAGMA foreign_keys); the default depends on how the application's SQLite " +
            "was compiled and is off in standard builds. The database file does not record whether applications enforce them, so " +
            "violations can exist even though the schema declares the keys. foreign_key_check reports them regardless of that setting."));

        return Guard(() =>
        {
            var violations = new List<ForeignKeyViolationGroup>();
            var errors = new List<ForeignKeyDefinitionError>();
            var failures = 0;
            var timedOut = false;
            foreach (var table in definitions.Select(d => d.Table).Distinct(StringComparer.Ordinal))
            {
                var remaining = _options.ForeignKeyTimeLimit - watch.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    timedOut = true;
                    break;
                }

                try
                {
                    var rows = session.Query(Statements.ForeignKeyCheck(table), _ct, remaining, _options.MaxForeignKeyViolationsPerTable);
                    violations.AddRange(rows.Rows
                        .GroupBy(r => (Parent: Text(r[2]), Id: Int(r[3])))
                        .OrderBy(g => g.Key.Id)
                        .Select(g => new ForeignKeyViolationGroup(table, g.Key.Parent, g.Key.Id, g.LongCount(), rows.Truncated)));
                }
                catch (TimeLimitExceededException)
                {
                    timedOut = true;
                    break;
                }
                catch (SqliteException ex) when (ex.Message.Contains("foreign key mismatch", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new ForeignKeyDefinitionError(table,
                        "The foreign key definition cannot be checked: its parent columns are neither the parent table's primary key " +
                        "nor covered by a UNIQUE index, or their number does not match. With enforcement on, every write to this " +
                        "table fails with 'foreign key mismatch'. " + SqliteErrors.Describe(ex)));
                }
                catch (SqliteException ex)
                {
                    failures++;
                    errors.Add(new ForeignKeyDefinitionError(table, "foreign_key_check failed: " + SqliteErrors.Describe(ex)));
                }
            }

            var rowsInViolation = violations.Sum(v => v.Count);
            var parts = new List<string>();
            if (violations.Count > 0)
            {
                parts.Add($"{Format.Number(rowsInViolation)} row(s) in {violations.Select(v => v.Table).Distinct().Count()} table(s) violate foreign keys" +
                          (violations.Any(v => v.Truncated) ? $" (at least; reading stopped at {Format.Number(_options.MaxForeignKeyViolationsPerTable)} per table)" : "") + ".");
            }

            if (errors.Count > failures)
            {
                parts.Add($"{errors.Count - failures} table(s) have foreign key definitions that cannot be checked.");
            }

            if (failures > 0)
            {
                parts.Add($"The check failed for {failures} table(s).");
            }

            if (timedOut)
            {
                parts.Add($"Stopped at the time limit of {_options.ForeignKeyTimeLimit.TotalSeconds:0.#} s; not every table was checked.");
            }

            var status = violations.Count > 0 || errors.Count > failures ? CheckStatus.Problem
                : timedOut ? CheckStatus.TimedOut
                : failures > 0 ? CheckStatus.Failed
                : CheckStatus.Ok;
            if (parts.Count == 0)
            {
                parts.Add($"No violations of {definitions.Count} foreign key definition(s).");
            }

            return Result(status, string.Join(" ", parts), violations, errors);
        }, (status, message) => Result(status, message));
    }

    private StorageResult MeasureStorage(ReadOnlySession session, DatabaseSettings settings, SqliteEngine engine, SchemaResult schema, DatabaseFile file)
    {
        var ratio = settings.PageCount > 0 ? (double)settings.FreelistCount / settings.PageCount : (double?)null;
        var watch = Stopwatch.StartNew();
        SizeBreakdown Breakdown(CheckStatus status, string message) => new()
        {
            Status = status,
            Message = message,
            Objects = [],
            ElapsedMs = watch.ElapsedMilliseconds,
        };

        SizeBreakdown breakdown;
        if (_ct.IsCancellationRequested)
        {
            _cancelled = true;
            breakdown = Breakdown(CheckStatus.Cancelled, CancelledBefore);
        }
        else if (!_options.SizeBreakdown)
        {
            breakdown = Breakdown(CheckStatus.Skipped, "Turned off in the options.");
        }
        else if (!engine.DbstatAvailable)
        {
            breakdown = Breakdown(CheckStatus.NotSupported,
                "Not supported by this SQLite build: it was compiled without SQLITE_ENABLE_DBSTAT_VTAB, so per-table and per-index " +
                "sizes cannot be measured. The page and freelist totals are exact.");
        }
        else if (settings.PageCount == 0)
        {
            breakdown = Breakdown(CheckStatus.Ok, "The database has no pages.");
        }
        else
        {
            breakdown = Guard(() =>
            {
                var tables = schema.Tables.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
                var indexes = schema.Indexes.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
                var rows = session.Query(Statements.Dbstat, _ct, _options.SizeBreakdownTimeLimit, maxRows: _options.MaxSchemaObjects * 2);
                var objects = rows.Rows.Select(r =>
                    {
                        var name = Text(r[0]);
                        var (kind, table) = indexes.TryGetValue(name, out var ix) ? ("index", ix.Table)
                            : tables.TryGetValue(name, out var t) && t.Kind != TableKind.Internal ? ("table", t.Name)
                            : ("internal", (string?)null);
                        return new ObjectSize
                        {
                            Name = name,
                            Kind = kind,
                            Table = table,
                            Pages = Long(r[1]),
                            Bytes = Long(r[2]),
                            PayloadBytes = Long(r[3]),
                            UnusedBytes = Long(r[4]),
                            Cells = Long(r[5]),
                        };
                    })
                    .OrderByDescending(o => o.Bytes).ThenBy(o => o.Name, StringComparer.Ordinal)
                    .ToList();
                var attributed = objects.Sum(o => o.Pages);
                return new SizeBreakdown
                {
                    Status = CheckStatus.Ok,
                    Message = $"{objects.Count} b-tree(s) measured with dbstat.",
                    Objects = objects,
                    UnattributedPages = Math.Max(0, settings.PageCount - attributed),
                    ElapsedMs = watch.ElapsedMilliseconds,
                };
            }, (status, message) => Breakdown(status, message));
        }

        var freelistBytes = settings.FreelistCount * settings.PageSize;
        return new StorageResult
        {
            Status = ratio >= IndexAnalyzer.FreelistRatioThreshold && settings.FreelistCount >= IndexAnalyzer.FreelistMinimumPages ? CheckStatus.Info : CheckStatus.Ok,
            Message = $"{Format.Number(settings.PageCount)} page(s) of {Format.Number(settings.PageSize)} bytes; " +
                      $"{Format.Number(settings.FreelistCount)} free page(s)" + (ratio is { } r ? $" ({Format.Percent(r)})." : "."),
            PageSize = settings.PageSize,
            PageCount = settings.PageCount,
            FreelistCount = settings.FreelistCount,
            FileSizeBytes = file.SizeBytes,
            WalSizeBytes = file.Wal.Exists ? file.Wal.SizeBytes : null,
            FreelistRatio = ratio,
            FreelistBytes = freelistBytes,
            Breakdown = breakdown,
        };
    }

    private static SchemaResult ApplySizes(SchemaResult schema, SizeBreakdown breakdown)
    {
        if (breakdown.Objects.Count == 0)
        {
            return schema;
        }

        var sizes = breakdown.Objects.ToDictionary(o => o.Name, o => o.Bytes, StringComparer.OrdinalIgnoreCase);
        return schema with
        {
            Tables = schema.Tables.Select(t => t with { SizeBytes = sizes.TryGetValue(t.Name, out var b) ? b : t.SizeBytes }).ToList(),
            Indexes = schema.Indexes.Select(i => i with { SizeBytes = sizes.TryGetValue(i.Name, out var b) ? b : i.SizeBytes }).ToList(),
        };
    }

    /// <summary>Runs a section, turning cancellation, time limits and SQLite errors into a status.</summary>
    private T Guard<T>(Func<T> body, Func<CheckStatus, string, T> fallback)
    {
        if (_ct.IsCancellationRequested)
        {
            _cancelled = true;
            return fallback(CheckStatus.Cancelled, CancelledBefore);
        }

        try
        {
            return body();
        }
        catch (OperationCanceledException) when (_ct.IsCancellationRequested)
        {
            _cancelled = true;
            return fallback(CheckStatus.Cancelled, "Cancelled while running; this section is incomplete.");
        }
        catch (TimeLimitExceededException ex)
        {
            return fallback(CheckStatus.TimedOut, ex.Message + " Raise the limit in the options to finish this check.");
        }
        catch (SqliteException ex)
        {
            return fallback(SqliteErrors.IsCorrupt(ex) ? CheckStatus.Problem : CheckStatus.Failed, SqliteErrors.Describe(ex));
        }
    }

    private InspectionReport Finish(
        DateTimeOffset inspectedAt, DatabaseFile file, SqliteEngine engine, DatabaseHeader? header, DatabaseSettings settings,
        SectionResult open, IntegrityResult integrity, SchemaResult schema, ForeignKeyResult foreignKeys, StorageResult storage,
        IReadOnlyList<Observation> observations)
    {
        CheckStatus[] statuses = [integrity.Status, schema.Status, foreignKeys.Status, storage.Status, storage.Breakdown.Status];
        var problems = integrity.Status == CheckStatus.Problem || foreignKeys.Status == CheckStatus.Problem ||
                       schema.Status == CheckStatus.Problem || storage.Breakdown.Status == CheckStatus.Problem;
        var incomplete = _cancelled || statuses.Any(s => s is CheckStatus.TimedOut or CheckStatus.Cancelled or CheckStatus.Failed);
        var status = problems ? OverallStatus.Problems
            : incomplete ? OverallStatus.Incomplete
            : observations.Any(o => o.Severity == ObservationSeverity.Consider) || statuses.Contains(CheckStatus.Warning) ? OverallStatus.Attention
            : OverallStatus.Healthy;

        var parts = new List<string>
        {
            integrity.Status switch
            {
                CheckStatus.Ok => integrity.Message,
                CheckStatus.Problem => integrity.Message,
                CheckStatus.Skipped => "Integrity check skipped.",
                _ => "Integrity check: " + Format.Status(integrity.Status).ToLowerInvariant() + ".",
            },
            foreignKeys.Status == CheckStatus.Ok && foreignKeys.Definitions.Count > 0 ? "No foreign key violations." : foreignKeys.Message,
            $"{schema.Tables.Count(t => t.Kind == TableKind.Table)} table(s), {schema.Indexes.Count} index(es), {Format.Bytes(file.SizeBytes)}.",
        };
        if (observations.Count > 0)
        {
            var consider = observations.Count(o => o.Severity == ObservationSeverity.Consider);
            parts.Add($"{observations.Count} observation(s), {consider} worth reviewing.");
        }

        if (_cancelled)
        {
            parts.Insert(0, "Cancelled; results are partial.");
        }

        return new InspectionReport
        {
            ToolVersion = DatabaseInspector.ToolVersion,
            InspectedAt = inspectedAt,
            Status = status,
            Summary = string.Join(" ", parts),
            Cancelled = _cancelled,
            ElapsedMs = _total.ElapsedMilliseconds,
            File = file,
            Engine = engine,
            Header = header,
            Settings = settings,
            Open = open,
            Integrity = integrity,
            Schema = schema,
            ForeignKeys = foreignKeys,
            Storage = storage,
            Observations = observations,
            Notices = SortedNotices(),
            Limits = _options.ToLimits(),
        };
    }

    private InspectionReport Unreadable(DateTimeOffset inspectedAt, DatabaseFile file, DatabaseHeader? header, string message, CheckStatus openStatus = CheckStatus.Failed)
    {
        var skipped = openStatus == CheckStatus.Cancelled ? CancelledBefore : NotOpened;
        var skipStatus = openStatus == CheckStatus.Cancelled ? CheckStatus.Cancelled : CheckStatus.Skipped;
        return new InspectionReport
        {
            ToolVersion = DatabaseInspector.ToolVersion,
            InspectedAt = inspectedAt,
            Status = openStatus == CheckStatus.Cancelled ? OverallStatus.Incomplete : OverallStatus.Unreadable,
            Summary = message,
            Cancelled = _cancelled,
            ElapsedMs = _total.ElapsedMilliseconds,
            File = file,
            Header = header,
            Open = new SectionResult(openStatus, message, _total.ElapsedMilliseconds),
            Integrity = new IntegrityResult
            {
                Mode = _options.IntegrityCheck,
                Status = skipStatus,
                Message = skipped,
                MaxErrors = _options.MaxIntegrityErrors,
                Messages = [],
                Truncated = false,
            },
            Schema = new SchemaResult
            {
                Status = skipStatus,
                Message = skipped,
                Tables = [],
                Indexes = [],
                ViewCount = 0,
                TriggerCount = 0,
                HasPlannerStatistics = false,
            },
            ForeignKeys = new ForeignKeyResult
            {
                Status = skipStatus,
                Message = skipped,
                Definitions = [],
                Violations = [],
                DefinitionErrors = [],
                MaxViolationsPerTable = _options.MaxForeignKeyViolationsPerTable,
            },
            Storage = new StorageResult
            {
                Status = skipStatus,
                Message = skipped,
                FileSizeBytes = file.SizeBytes,
                WalSizeBytes = file.Wal.Exists ? file.Wal.SizeBytes : null,
                Breakdown = new SizeBreakdown { Status = skipStatus, Message = skipped, Objects = [] },
            },
            Observations = [],
            Notices = SortedNotices(),
            Limits = _options.ToLimits(),
        };
    }

    private List<Notice> SortedNotices() =>
        _notices.OrderByDescending(n => n.Severity).ThenBy(n => n.Code, StringComparer.Ordinal).ToList();

    private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";

    private static int Int(object? value) => value is null ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);

    private static long Long(object? value) => value is null ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
}

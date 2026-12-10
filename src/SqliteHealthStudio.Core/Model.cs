namespace SqliteHealthStudio.Core;

/// <summary>Outcome of one check or section.</summary>
public enum CheckStatus
{
    /// <summary>The check ran and found nothing to report.</summary>
    Ok,
    /// <summary>The check ran; there is something worth reading but nothing is wrong.</summary>
    Info,
    /// <summary>The check ran and found something that deserves attention.</summary>
    Warning,
    /// <summary>The check ran and found a defect (corruption, constraint violations).</summary>
    Problem,
    /// <summary>The check was turned off in the options or could not run because an earlier step failed.</summary>
    Skipped,
    /// <summary>The check needs a SQLite feature that this SQLite build does not have.</summary>
    NotSupported,
    /// <summary>The check hit its time or row limit; results are partial.</summary>
    TimedOut,
    /// <summary>The inspection was cancelled before or during the check.</summary>
    Cancelled,
    /// <summary>SQLite returned an error; see the message.</summary>
    Failed,
}

/// <summary>Overall verdict of an inspection.</summary>
public enum OverallStatus
{
    /// <summary>All checks that ran passed and there are no observations to review.</summary>
    Healthy,
    /// <summary>Checks passed, but there are observations worth reviewing.</summary>
    Attention,
    /// <summary>Integrity errors, foreign key violations or broken foreign key definitions were found.</summary>
    Problems,
    /// <summary>No problems were found, but at least one check did not finish.</summary>
    Incomplete,
    /// <summary>The file could not be opened or read as a SQLite database.</summary>
    Unreadable,
}

public enum IntegrityCheckMode
{
    /// <summary><c>PRAGMA integrity_check(N)</c>: b-trees, indexes, constraints. Slower.</summary>
    Full,
    /// <summary><c>PRAGMA quick_check(N)</c>: b-tree structure only, no index content cross-check. Faster.</summary>
    Quick,
    /// <summary>Do not run an integrity check.</summary>
    Skip,
}

public enum ObservationSeverity
{
    /// <summary>Background information; usually nothing to do.</summary>
    Info,
    /// <summary>Worth a review by someone who knows the application's queries.</summary>
    Consider,
}

public enum NoticeSeverity
{
    Info,
    Warning,
}

/// <summary>The complete result of one inspection. Contains schema names, counts and statistics, never row values.</summary>
public sealed record InspectionReport
{
    public required string ToolVersion { get; init; }
    public DateTimeOffset? InspectedAt { get; init; }
    public required OverallStatus Status { get; init; }
    public required string Summary { get; init; }
    public required bool Cancelled { get; init; }
    public required long ElapsedMs { get; init; }
    public required DatabaseFile File { get; init; }
    public SqliteEngine? Engine { get; init; }
    public DatabaseHeader? Header { get; init; }
    public DatabaseSettings? Settings { get; init; }
    public required SectionResult Open { get; init; }
    public required IntegrityResult Integrity { get; init; }
    public required SchemaResult Schema { get; init; }
    public required ForeignKeyResult ForeignKeys { get; init; }
    public required StorageResult Storage { get; init; }
    public required IReadOnlyList<Observation> Observations { get; init; }
    public required IReadOnlyList<Notice> Notices { get; init; }
    public required InspectionLimits Limits { get; init; }
}

public sealed record SectionResult(CheckStatus Status, string Message, long ElapsedMs = 0);

/// <summary>The inspected file and its SQLite side files.</summary>
public sealed record DatabaseFile
{
    public required string FileName { get; init; }
    /// <summary>Absolute path. Reports omit it unless asked to include it.</summary>
    public string? FullPath { get; init; }
    public required long SizeBytes { get; init; }
    public required SideFile Wal { get; init; }
    public required SideFile Shm { get; init; }
    public required SideFile Journal { get; init; }
}

public sealed record SideFile(string Suffix, bool Exists, long SizeBytes);

public sealed record SqliteEngine
{
    public required string Version { get; init; }
    public required bool DbstatAvailable { get; init; }
    public required bool ExtensionLoadingDisabled { get; init; }
    /// <summary>A few compile options that change what this tool can report, sorted.</summary>
    public required IReadOnlyList<string> RelevantCompileOptions { get; init; }
}

/// <summary>Fields of the 100-byte database header, read directly from the file.</summary>
public sealed record DatabaseHeader
{
    public required int PageSize { get; init; }
    public required int WriteVersion { get; init; }
    public required int ReadVersion { get; init; }
    public required int ReservedBytesPerPage { get; init; }
    public required uint FileChangeCounter { get; init; }
    public required uint PageCount { get; init; }
    public required bool PageCountValid { get; init; }
    public required uint FirstFreelistTrunkPage { get; init; }
    public required uint FreelistPageCount { get; init; }
    public required uint SchemaCookie { get; init; }
    public required uint SchemaFormat { get; init; }
    public required string TextEncoding { get; init; }
    public required int UserVersion { get; init; }
    public required int ApplicationId { get; init; }
    public required bool AutoVacuum { get; init; }
    public required bool IncrementalVacuum { get; init; }
    public required uint WriterSqliteVersionNumber { get; init; }

    /// <summary>True when the header says the database uses write-ahead logging (file format 2).</summary>
    public bool IsWalMode => WriteVersion == 2 || ReadVersion == 2;
}

/// <summary>Values reported by read-only PRAGMAs.</summary>
public sealed record DatabaseSettings
{
    public required string JournalMode { get; init; }
    public required long PageSize { get; init; }
    public required long PageCount { get; init; }
    public required long FreelistCount { get; init; }
    public required string AutoVacuum { get; init; }
    public required string Encoding { get; init; }
    public required long UserVersion { get; init; }
    public required long ApplicationId { get; init; }
    public required long SchemaVersion { get; init; }
}

public sealed record IntegrityResult
{
    public required IntegrityCheckMode Mode { get; init; }
    public required CheckStatus Status { get; init; }
    public required string Message { get; init; }
    public required int MaxErrors { get; init; }
    /// <summary>Messages from SQLite, at most <see cref="MaxErrors"/>. They name tables, indexes, pages and rowids, not values.</summary>
    public required IReadOnlyList<string> Messages { get; init; }
    public required bool Truncated { get; init; }
    public long ElapsedMs { get; init; }
}

public enum TableKind
{
    Table,
    Virtual,
    Shadow,
    Internal,
}

public enum RowCountState
{
    Counted,
    NotRequested,
    NotApplicable,
    TimedOut,
    Cancelled,
    Failed,
}

public sealed record TableInfo
{
    public required string Name { get; init; }
    public required TableKind Kind { get; init; }
    public required bool WithoutRowid { get; init; }
    public required bool Strict { get; init; }
    public int? ColumnCount { get; init; }
    public required IReadOnlyList<string> PrimaryKey { get; init; }
    /// <summary>The table has a single INTEGER PRIMARY KEY column that aliases the rowid.</summary>
    public required bool HasRowidAlias { get; init; }
    public long? RowCount { get; init; }
    public required RowCountState RowCountState { get; init; }
    public required int IndexCount { get; init; }
    public required int ForeignKeyCount { get; init; }
    /// <summary>Bytes used by the table b-tree (dbstat), when available.</summary>
    public long? SizeBytes { get; init; }
    public string? Error { get; init; }
}

public sealed record IndexColumn(string Name, bool Descending, string Collation)
{
    /// <summary>Marker used as <see cref="Name"/> for an expression column.</summary>
    public const string ExpressionMarker = "<expression>";

    /// <summary>Marker used as <see cref="Name"/> for the rowid.</summary>
    public const string RowidMarker = "<rowid>";

    public bool IsExpression => Name == ExpressionMarker;

    public override string ToString() =>
        Name + (Descending ? " DESC" : "") + (string.Equals(Collation, "BINARY", StringComparison.OrdinalIgnoreCase) ? "" : " COLLATE " + Collation);
}

public sealed record IndexInfo
{
    public required string Name { get; init; }
    public required string Table { get; init; }
    public required bool Unique { get; init; }
    /// <summary><c>c</c> (CREATE INDEX), <c>u</c> (UNIQUE constraint) or <c>pk</c> (PRIMARY KEY).</summary>
    public required string Origin { get; init; }
    public required bool Partial { get; init; }
    public required IReadOnlyList<IndexColumn> Columns { get; init; }
    /// <summary>The CREATE INDEX statement; null for indexes SQLite creates for constraints.</summary>
    public string? Sql { get; init; }
    public long? SizeBytes { get; init; }

    public bool HasExpression => Columns.Any(c => c.IsExpression);

    public string Describe() =>
        Sql ?? $"automatic index for a {(Origin == "pk" ? "PRIMARY KEY" : "UNIQUE")} constraint on {Table}({string.Join(", ", Columns)})";
}

public sealed record SchemaResult
{
    public required CheckStatus Status { get; init; }
    public required string Message { get; init; }
    public required IReadOnlyList<TableInfo> Tables { get; init; }
    public required IReadOnlyList<IndexInfo> Indexes { get; init; }
    public required int ViewCount { get; init; }
    public required int TriggerCount { get; init; }
    public required bool HasPlannerStatistics { get; init; }
    public long ElapsedMs { get; init; }
}

public sealed record ForeignKeyDefinition
{
    public required string Table { get; init; }
    public required int Id { get; init; }
    public required string ParentTable { get; init; }
    public required IReadOnlyList<string> ChildColumns { get; init; }
    /// <summary>Parent columns; empty when the definition refers to the parent's primary key implicitly.</summary>
    public required IReadOnlyList<string> ParentColumns { get; init; }
    public required string OnUpdate { get; init; }
    public required string OnDelete { get; init; }

    public string Describe() =>
        $"{Table}({string.Join(", ", ChildColumns)}) REFERENCES {ParentTable}" +
        (ParentColumns.Count > 0 ? $"({string.Join(", ", ParentColumns)})" : "");
}

/// <summary>Rows of one child table that violate one foreign key. Counts only; rowids are not kept.</summary>
public sealed record ForeignKeyViolationGroup(string Table, string ParentTable, int ForeignKeyId, long Count, bool Truncated);

public sealed record ForeignKeyDefinitionError(string Table, string Message);

public sealed record ForeignKeyResult
{
    public required CheckStatus Status { get; init; }
    public required string Message { get; init; }
    public required IReadOnlyList<ForeignKeyDefinition> Definitions { get; init; }
    public required IReadOnlyList<ForeignKeyViolationGroup> Violations { get; init; }
    public required IReadOnlyList<ForeignKeyDefinitionError> DefinitionErrors { get; init; }
    public required int MaxViolationsPerTable { get; init; }
    public long ElapsedMs { get; init; }
}

public sealed record ObjectSize
{
    public required string Name { get; init; }
    /// <summary><c>table</c>, <c>index</c> or <c>internal</c> (the schema table and other SQLite-owned b-trees).</summary>
    public required string Kind { get; init; }
    public string? Table { get; init; }
    public required long Pages { get; init; }
    public required long Bytes { get; init; }
    public required long PayloadBytes { get; init; }
    public required long UnusedBytes { get; init; }
    public required long Cells { get; init; }
}

public sealed record SizeBreakdown
{
    public required CheckStatus Status { get; init; }
    public required string Message { get; init; }
    public required IReadOnlyList<ObjectSize> Objects { get; init; }
    /// <summary>Pages that belong to no b-tree: freelist, pointer-map and lock-byte pages.</summary>
    public long? UnattributedPages { get; init; }
    public long ElapsedMs { get; init; }
}

public sealed record StorageResult
{
    public required CheckStatus Status { get; init; }
    public required string Message { get; init; }
    public long? PageSize { get; init; }
    public long? PageCount { get; init; }
    public long? FreelistCount { get; init; }
    public required long FileSizeBytes { get; init; }
    public long? WalSizeBytes { get; init; }
    public double? FreelistRatio { get; init; }
    public long? FreelistBytes { get; init; }
    public required SizeBreakdown Breakdown { get; init; }
}

public enum ObservationCategory
{
    Index,
    ForeignKey,
    Table,
    Storage,
    Planner,
}

/// <summary>An explainable observation: which rule fired, on what, and the evidence it used.</summary>
public sealed record Observation
{
    public required string RuleId { get; init; }
    public required ObservationCategory Category { get; init; }
    public required ObservationSeverity Severity { get; init; }
    public required string Subject { get; init; }
    public required string Title { get; init; }
    public required string Explanation { get; init; }
    public required IReadOnlyList<string> Evidence { get; init; }
    public required string Caveat { get; init; }
}

public sealed record Notice(string Code, NoticeSeverity Severity, string Title, string Text);

/// <summary>The limits an inspection ran with, echoed into reports.</summary>
public sealed record InspectionLimits
{
    public required IntegrityCheckMode IntegrityCheck { get; init; }
    public required int MaxIntegrityErrors { get; init; }
    public required double IntegrityTimeLimitSeconds { get; init; }
    public required bool CountRows { get; init; }
    public required double RowCountTimeLimitSeconds { get; init; }
    public required int MaxForeignKeyViolationsPerTable { get; init; }
    public required double ForeignKeyTimeLimitSeconds { get; init; }
    public required bool SizeBreakdown { get; init; }
    public required double SizeBreakdownTimeLimitSeconds { get; init; }
    public required double BusyTimeoutSeconds { get; init; }
    public required bool ConsistentSnapshot { get; init; }
    public required bool Immutable { get; init; }
}

/// <summary>Progress of a running inspection.</summary>
public sealed record InspectionProgress(int Step, int TotalSteps, string Message);

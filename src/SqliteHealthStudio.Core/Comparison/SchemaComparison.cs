namespace SqliteHealthStudio.Core.Comparison;

/// <summary>Overall result of a schema comparison.</summary>
public enum ComparisonStatus
{
    /// <summary>Both schemas were read and no differences were found.</summary>
    Identical,
    /// <summary>Both schemas were read and at least one difference was found.</summary>
    Different,
    /// <summary>A schema could not be read completely (time limit, object limit or cancellation); no differences are reported.</summary>
    Incomplete,
    /// <summary>At least one file could not be opened or read as a SQLite database; no differences are reported.</summary>
    Unreadable,
}

public enum SchemaChange
{
    /// <summary>Only in the right-hand database.</summary>
    Added,
    /// <summary>Only in the left-hand database.</summary>
    Removed,
    /// <summary>In both, with a different property.</summary>
    Changed,
}

/// <summary>The kind of schema object a difference is about. The order is the order of the report sections.</summary>
public enum SchemaObjectType
{
    Table,
    Column,
    Index,
    ForeignKey,
    View,
    Trigger,
}

/// <summary>
/// The result of comparing the schemas of two databases (left = before, right = after). Contains names, declared types,
/// defaults and normalized SQL text, never row values.
/// </summary>
public sealed record SchemaComparison
{
    public required string ToolVersion { get; init; }
    public DateTimeOffset? ComparedAt { get; init; }
    public required ComparisonStatus Status { get; init; }
    public required string Summary { get; init; }
    public required bool Cancelled { get; init; }
    public required long ElapsedMs { get; init; }
    public required ComparedDatabase Left { get; init; }
    public required ComparedDatabase Right { get; init; }
    public required DifferenceCounts Counts { get; init; }
    /// <summary>Sorted by object type, table, name, change and property; empty unless both schemas were read.</summary>
    public required IReadOnlyList<SchemaDifference> Differences { get; init; }
    /// <summary>Notes about the comparison as a whole; notes about one file are in <see cref="ComparedDatabase.Notices"/>.</summary>
    public required IReadOnlyList<Notice> Notices { get; init; }
    public required ComparisonLimits Limits { get; init; }
}

public sealed record DifferenceCounts(int Added, int Removed, int Changed)
{
    public int Total => Added + Removed + Changed;
}

/// <summary>One side of a comparison.</summary>
public sealed record ComparedDatabase
{
    public required string FileName { get; init; }
    /// <summary>Absolute path. Exports omit it unless asked to include it.</summary>
    public string? FullPath { get; init; }
    public required long SizeBytes { get; init; }
    /// <summary><see cref="CheckStatus.Ok"/> when the schema was read completely.</summary>
    public required CheckStatus Status { get; init; }
    public required string Message { get; init; }
    /// <summary>Version of the SQLite library that read the file.</summary>
    public string? SqliteVersion { get; init; }
    /// <summary>The SQLite version that last wrote the file, from its header.</summary>
    public string? WrittenBySqliteVersion { get; init; }
    public string? JournalMode { get; init; }
    public required int TableCount { get; init; }
    public required int IndexCount { get; init; }
    public required int ViewCount { get; init; }
    public required int TriggerCount { get; init; }
    public required IReadOnlyList<Notice> Notices { get; init; }
    public long ElapsedMs { get; init; }
}

/// <summary>
/// One added, removed or changed schema element. <see cref="Left"/> and <see cref="Right"/> hold the definition (added and
/// removed) or the old and new value of <see cref="Property"/> (changed).
/// </summary>
public sealed record SchemaDifference
{
    public required SchemaChange Change { get; init; }
    public required SchemaObjectType ObjectType { get; init; }
    /// <summary>The table a column, index, foreign key or trigger belongs to; null for tables and views.</summary>
    public string? Table { get; init; }
    /// <summary>
    /// The object's name: a table, view, trigger or index name, a column name, <c>UNIQUE (a, b)</c> for a UNIQUE constraint,
    /// or <c>(a) REFERENCES parent(b)</c> for a foreign key.
    /// </summary>
    public required string Name { get; init; }
    /// <summary>For <see cref="SchemaChange.Changed"/>: which property differs (<see cref="SchemaProperties"/>).</summary>
    public string? Property { get; init; }
    public string? Left { get; init; }
    public string? Right { get; init; }
    /// <summary>A sentence for people, such as "Column orders.total: declared type changed from REAL to NUMERIC."</summary>
    public required string Description { get; init; }
}

/// <summary>Values of <see cref="SchemaDifference.Property"/>, in report order.</summary>
public static class SchemaProperties
{
    public const string Name = "name";
    public const string Kind = "kind";
    public const string Table = "table";
    public const string WithoutRowid = "without_rowid";
    public const string Strict = "strict";
    public const string PrimaryKey = "primary_key";
    public const string ColumnOrder = "column_order";
    public const string DeclaredType = "declared_type";
    public const string NotNull = "not_null";
    public const string DefaultValue = "default_value";
    public const string Generated = "generated";
    public const string Unique = "unique";
    public const string Columns = "columns";
    public const string Partial = "partial";
    public const string OnUpdate = "on_update";
    public const string OnDelete = "on_delete";
    public const string Match = "match";
    public const string Definition = "definition";

    internal static readonly IReadOnlyList<string> Order =
    [
        Name, Kind, Table, WithoutRowid, Strict, PrimaryKey, ColumnOrder, DeclaredType, NotNull, DefaultValue, Generated, Unique,
        Columns, Partial, OnUpdate, OnDelete, Match, Definition,
    ];
}

/// <summary>The limits a comparison ran with, echoed into exports.</summary>
public sealed record ComparisonLimits
{
    public required double TimeLimitSeconds { get; init; }
    public required int MaxSchemaObjects { get; init; }
    public required double BusyTimeoutSeconds { get; init; }
    public required bool Immutable { get; init; }
}

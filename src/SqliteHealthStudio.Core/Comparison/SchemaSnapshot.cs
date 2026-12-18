namespace SqliteHealthStudio.Core.Comparison;

/// <summary>
/// The normalized schema of one database, read from <c>sqlite_schema</c> and the <c>table_xinfo</c>, <c>index_list</c>,
/// <c>index_xinfo</c> and <c>foreign_key_list</c> PRAGMAs. Contains names, declared types, defaults and SQL text, never
/// row values. Lists are sorted by name (ASCII case-insensitive, then ordinal), so two reads of the same schema are equal.
/// Objects whose names start with <c>sqlite_</c> are SQLite's own and are left out, and so are the shadow tables in which
/// virtual tables such as FTS5 keep their data.
/// </summary>
public sealed record SchemaSnapshot
{
    public required IReadOnlyList<SchemaTable> Tables { get; init; }
    public required IReadOnlyList<SchemaView> Views { get; init; }
    public required IReadOnlyList<SchemaTrigger> Triggers { get; init; }

    public static SchemaSnapshot Empty { get; } = new() { Tables = [], Views = [], Triggers = [] };
}

/// <summary>A table. Virtual tables have no columns, indexes or foreign keys here: only their CREATE statement is compared.</summary>
public sealed record SchemaTable
{
    public required string Name { get; init; }
    public required TableKind Kind { get; init; }
    public required bool WithoutRowid { get; init; }
    public required bool Strict { get; init; }
    /// <summary>In declaration order.</summary>
    public required IReadOnlyList<SchemaColumn> Columns { get; init; }
    /// <summary>Primary key columns in key order; empty when the table has no declared primary key.</summary>
    public required IReadOnlyList<string> PrimaryKey { get; init; }
    /// <summary>Indexes from CREATE INDEX (origin <c>c</c>) and UNIQUE constraints (origin <c>u</c>), sorted by name.</summary>
    public required IReadOnlyList<SchemaIndex> Indexes { get; init; }
    /// <summary>Sorted by child columns, parent table and parent columns.</summary>
    public required IReadOnlyList<SchemaForeignKey> ForeignKeys { get; init; }
    /// <summary>The CREATE statement from sqlite_schema with whitespace and comments normalized (<see cref="SqlText.Normalize"/>).</summary>
    public required string Sql { get; init; }
}

public enum ColumnGeneration
{
    None,
    Virtual,
    Stored,
}

public sealed record SchemaColumn
{
    public required string Name { get; init; }
    /// <summary>Position in the table (the <c>cid</c> of <c>table_xinfo</c>), starting at 0.</summary>
    public required int Position { get; init; }
    /// <summary>The declared type as written, or an empty string when the column has none.</summary>
    public required string DeclaredType { get; init; }
    public required bool NotNull { get; init; }
    /// <summary>The DEFAULT expression as written, or null.</summary>
    public string? DefaultValue { get; init; }
    /// <summary>1-based position in the primary key, or 0.</summary>
    public required int PrimaryKeyPosition { get; init; }
    public required ColumnGeneration Generated { get; init; }

    /// <summary>A short column definition such as <c>TEXT NOT NULL DEFAULT 'x'</c>.</summary>
    public string Describe() =>
        string.Join(" ", new[]
        {
            DeclaredType.Length > 0 ? DeclaredType : "(no declared type)",
            NotNull ? "NOT NULL" : null,
            DefaultValue is not null ? "DEFAULT " + DefaultValue : null,
            Generated switch
            {
                ColumnGeneration.Virtual => "GENERATED (VIRTUAL)",
                ColumnGeneration.Stored => "GENERATED (STORED)",
                _ => null,
            },
        }.OfType<string>());
}

public sealed record SchemaIndex
{
    public required string Name { get; init; }
    public required string Table { get; init; }
    public required bool Unique { get; init; }
    /// <summary><c>c</c> (CREATE INDEX) or <c>u</c> (UNIQUE constraint).</summary>
    public required string Origin { get; init; }
    public required bool Partial { get; init; }
    /// <summary>Key columns in order; expressions are <see cref="IndexColumn.ExpressionMarker"/>.</summary>
    public required IReadOnlyList<IndexColumn> Columns { get; init; }
    /// <summary>The normalized CREATE INDEX statement; null for UNIQUE constraints.</summary>
    public string? Sql { get; init; }

    public bool IsConstraint => Origin != "c";

    public bool HasExpression => Columns.Any(c => c.IsExpression);

    /// <summary><c>UNIQUE (a, b)</c> for a constraint; <see cref="Name"/> for an index.</summary>
    public string DisplayName => IsConstraint ? "UNIQUE (" + DescribeColumns() + ")" : Name;

    public string DescribeColumns() =>
        string.Join(", ", Columns.Select(c => (c.IsExpression || c.Name == IndexColumn.RowidMarker ? c.Name : SqlNames.Display(c.Name)) +
                                              (c.Descending ? " DESC" : "") +
                                              (string.Equals(c.Collation, "BINARY", StringComparison.OrdinalIgnoreCase) ? "" : " COLLATE " + c.Collation)));

    public string Describe() => Sql ?? $"UNIQUE constraint on {SqlNames.Display(Table)}({DescribeColumns()})";
}

public sealed record SchemaForeignKey
{
    public required IReadOnlyList<string> Columns { get; init; }
    public required string ParentTable { get; init; }
    /// <summary>Empty when the definition refers to the parent's primary key implicitly.</summary>
    public required IReadOnlyList<string> ParentColumns { get; init; }
    public required string OnUpdate { get; init; }
    public required string OnDelete { get; init; }
    public required string Match { get; init; }

    /// <summary><c>(a, b) REFERENCES parent(x, y)</c>.</summary>
    public string DisplayName =>
        "(" + string.Join(", ", Columns.Select(SqlNames.Display)) + ") REFERENCES " + SqlNames.Display(ParentTable) +
        (ParentColumns.Count > 0 ? "(" + string.Join(", ", ParentColumns.Select(SqlNames.Display)) + ")" : "");

    public string Describe() =>
        DisplayName +
        (OnUpdate is "NO ACTION" or "" ? "" : " ON UPDATE " + OnUpdate) +
        (OnDelete is "NO ACTION" or "" ? "" : " ON DELETE " + OnDelete) +
        (Match is "NONE" or "" ? "" : " MATCH " + Match);
}

/// <summary>A view. Only its normalized CREATE VIEW statement is read; the view is never queried.</summary>
public sealed record SchemaView(string Name, string Sql);

/// <summary>A trigger. Only its normalized CREATE TRIGGER statement is read; triggers are disabled on the connection.</summary>
public sealed record SchemaTrigger(string Name, string Table, string Sql);

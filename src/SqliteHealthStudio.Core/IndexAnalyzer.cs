using System.Globalization;

namespace SqliteHealthStudio.Core;

/// <summary>
/// Conservative, explainable observations about indexes, keys and storage. Each one names the rule, the evidence it
/// used and why it may not apply. None of them is advice to change anything, and nothing is ever changed.
/// </summary>
public static class IndexAnalyzer
{
    public const string DuplicateIndex = "SHS-IDX-001";
    public const string PrefixIndex = "SHS-IDX-002";
    public const string ForeignKeyWithoutIndex = "SHS-FK-001";
    public const string ForeignKeyMissingParent = "SHS-FK-002";
    public const string TableWithoutPrimaryKey = "SHS-TBL-001";
    public const string LargeTableWithoutIndex = "SHS-TBL-002";
    public const string NoPlannerStatistics = "SHS-PLAN-001";
    public const string HighFreelistRatio = "SHS-STO-001";

    /// <summary>Row count from which a table without any index is mentioned.</summary>
    public const long LargeTableRows = 10_000;

    /// <summary>Share of free pages from which the freelist is mentioned.</summary>
    public const double FreelistRatioThreshold = 0.25;

    public const long FreelistMinimumPages = 16;

    public static IReadOnlyList<Observation> Analyze(SchemaResult schema, ForeignKeyResult foreignKeys, StorageResult storage)
    {
        var observations = new List<Observation>();
        var tables = schema.Tables.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
        var indexesByTable = schema.Indexes
            .GroupBy(i => i.Table, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(i => i.Name, StringComparer.Ordinal).ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var (table, indexes) in indexesByTable)
        {
            AnalyzeIndexes(table, indexes, observations);
        }

        foreach (var fk in foreignKeys.Definitions)
        {
            if (!tables.TryGetValue(fk.Table, out var child) || child.Kind != TableKind.Table)
            {
                continue;
            }

            if (!tables.ContainsKey(fk.ParentTable))
            {
                observations.Add(new Observation
                {
                    RuleId = ForeignKeyMissingParent,
                    Category = ObservationCategory.ForeignKey,
                    Severity = ObservationSeverity.Consider,
                    Subject = fk.Table,
                    Title = $"Foreign key on {fk.Table} references a table that does not exist: {fk.ParentTable}",
                    Explanation =
                        "The parent table named in the definition is not in the schema. With foreign key enforcement on, " +
                        "inserting or updating a non-NULL value in the child columns fails, and foreign_key_check reports " +
                        "every such row as a violation.",
                    Evidence = [$"Definition: {fk.Describe()}", $"No table named {fk.ParentTable} in sqlite_schema"],
                    Caveat = "The parent table may be created later by the application, or live in another attached database.",
                });
            }

            indexesByTable.TryGetValue(fk.Table, out var childIndexes);
            if (!IsSupported(fk, child, childIndexes ?? []))
            {
                var evidence = new List<string>
                {
                    $"Definition: {fk.Describe()}",
                    childIndexes is { Count: > 0 }
                        ? $"Indexes on {fk.Table}: " + string.Join("; ", childIndexes.Select(i => $"{i.Name}({string.Join(", ", i.Columns)})"))
                        : $"{fk.Table} has no indexes",
                };
                if (child.RowCount is { } rows)
                {
                    evidence.Add($"{fk.Table} has {rows.ToString("N0", CultureInfo.InvariantCulture)} rows");
                }

                observations.Add(new Observation
                {
                    RuleId = ForeignKeyWithoutIndex,
                    Category = ObservationCategory.ForeignKey,
                    Severity = ObservationSeverity.Consider,
                    Subject = fk.Table,
                    Title = $"No index on {fk.Table}({string.Join(", ", fk.ChildColumns)}) for its foreign key to {fk.ParentTable}",
                    Explanation =
                        $"When an application enables foreign keys (PRAGMA foreign_keys=ON) and deletes or changes the key of a row in " +
                        $"{fk.ParentTable}, SQLite looks for matching rows in {fk.Table}. No index on {fk.Table} starts with " +
                        $"the column(s) {string.Join(", ", fk.ChildColumns)}, so each such lookup scans the whole table.",
                    Evidence = evidence,
                    Caveat =
                        "This only matters if the application enables foreign key enforcement and deletes or re-keys parent rows, " +
                        "or queries the child table by these columns. Small tables scan quickly.",
                });
            }
        }

        foreach (var table in schema.Tables.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            if (table.Kind != TableKind.Table)
            {
                continue;
            }

            if (!table.WithoutRowid && table.PrimaryKey.Count == 0 && table.Error is null)
            {
                observations.Add(new Observation
                {
                    RuleId = TableWithoutPrimaryKey,
                    Category = ObservationCategory.Table,
                    Severity = ObservationSeverity.Info,
                    Subject = table.Name,
                    Title = $"{table.Name} has no declared primary key",
                    Explanation =
                        "Rows are identified only by SQLite's implicit rowid. A rowid that is not aliased by an INTEGER PRIMARY KEY " +
                        "column can change when the database is vacuumed, so anything that stores these rowids elsewhere can break.",
                    Evidence = [$"PRAGMA table_xinfo({table.Name}) lists no primary key column", "The table is a rowid table"],
                    Caveat = "Normal for logs, staging and append-only tables that nothing references by rowid.",
                });
            }

            if (table.RowCount >= LargeTableRows && table.IndexCount == 0)
            {
                observations.Add(new Observation
                {
                    RuleId = LargeTableWithoutIndex,
                    Category = ObservationCategory.Table,
                    Severity = ObservationSeverity.Info,
                    Subject = table.Name,
                    Title = $"{table.Name} has {table.RowCount.Value.ToString("N0", CultureInfo.InvariantCulture)} rows and no indexes",
                    Explanation =
                        "Every lookup by a column other than the rowid " + (table.HasRowidAlias ? "(or its INTEGER PRIMARY KEY alias) " : "") +
                        "reads the whole table.",
                    Evidence =
                    [
                        $"Row count: {table.RowCount.Value.ToString("N0", CultureInfo.InvariantCulture)} (threshold {LargeTableRows.ToString("N0", CultureInfo.InvariantCulture)})",
                        "PRAGMA index_list returned no indexes",
                    ],
                    Caveat = "Fine if the table is only read in full, written to, or looked up by rowid. Every index also costs space and write time.",
                });
            }
        }

        var userIndexes = schema.Indexes.Count(i => i.Origin == "c" && !i.Table.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase));
        if (userIndexes > 0 && !schema.HasPlannerStatistics && schema.Status is CheckStatus.Ok or CheckStatus.Info)
        {
            observations.Add(new Observation
            {
                RuleId = NoPlannerStatistics,
                Category = ObservationCategory.Planner,
                Severity = ObservationSeverity.Info,
                Subject = "sqlite_stat1",
                Title = "No query planner statistics (sqlite_stat1 is absent)",
                Explanation =
                    "ANALYZE (or PRAGMA optimize) has not been run, so the query planner chooses between the " +
                    $"{userIndexes.ToString(CultureInfo.InvariantCulture)} index(es) using built-in estimates.",
                Evidence = ["No sqlite_stat1 table in sqlite_schema", $"User-created indexes: {userIndexes.ToString(CultureInfo.InvariantCulture)}"],
                Caveat =
                    "The built-in estimates work well for most schemas. SQLite recommends running PRAGMA optimize from the application; " +
                    "this tool never runs ANALYZE because that writes to the database.",
            });
        }

        if (storage.FreelistRatio is { } ratio && ratio >= FreelistRatioThreshold && storage.FreelistCount >= FreelistMinimumPages)
        {
            observations.Add(new Observation
            {
                RuleId = HighFreelistRatio,
                Category = ObservationCategory.Storage,
                Severity = ObservationSeverity.Info,
                Subject = "freelist",
                Title = $"{ratio.ToString("P0", CultureInfo.InvariantCulture)} of the database pages are free",
                Explanation =
                    "Free pages are left behind by deleted data. SQLite reuses them for new data, but the file does not shrink " +
                    "unless the database is vacuumed (or uses auto_vacuum).",
                Evidence =
                [
                    $"PRAGMA freelist_count: {storage.FreelistCount?.ToString("N0", CultureInfo.InvariantCulture)}",
                    $"PRAGMA page_count: {storage.PageCount?.ToString("N0", CultureInfo.InvariantCulture)}",
                    $"Free space: {Format.Bytes(storage.FreelistBytes ?? 0)}",
                ],
                Caveat =
                    "Not a defect. If the space matters, the application owner can run VACUUM with a backup and no other " +
                    "connections; this tool never runs VACUUM.",
            });
        }

        return observations
            .OrderBy(o => o.RuleId, StringComparer.Ordinal)
            .ThenBy(o => o.Subject, StringComparer.Ordinal)
            .ThenBy(o => o.Title, StringComparer.Ordinal)
            .ToList();
    }

    private static void AnalyzeIndexes(string table, List<IndexInfo> indexes, List<Observation> observations)
    {
        var eligible = indexes.Where(i => !i.Partial && !i.HasExpression && i.Columns.Count > 0).ToList();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < eligible.Count; i++)
        {
            for (var j = i + 1; j < eligible.Count; j++)
            {
                var a = eligible[i];
                var b = eligible[j];
                if (!SameKeys(a.Columns, b.Columns))
                {
                    continue;
                }

                // Prefer to name the plain, non-unique index as the one that adds nothing.
                var (candidate, other) = Rank(a) <= Rank(b) ? (a, b) : (b, a);
                reported.Add(candidate.Name);
                observations.Add(new Observation
                {
                    RuleId = DuplicateIndex,
                    Category = ObservationCategory.Index,
                    Severity = ObservationSeverity.Consider,
                    Subject = candidate.Name,
                    Title = $"Indexes {candidate.Name} and {other.Name} on {table} have the same key columns",
                    Explanation =
                        $"Both index {table}({string.Join(", ", a.Columns)}) with the same order, direction and collation. " +
                        "SQLite can answer the same lookups with either, so one of them likely adds write cost and storage " +
                        "without speeding up any query.",
                    Evidence = [$"{candidate.Name}: {candidate.Describe()}", $"{other.Name}: {other.Describe()}"],
                    Caveat = candidate.Unique || candidate.Origin != "c"
                        ? "Both enforce uniqueness or a constraint; one may exist for compatibility. Automatic indexes can only be removed by changing the table definition."
                        : $"{candidate.Name} is not unique, so it is the likelier candidate. Check for queries that name it with INDEXED BY, and measure before changing anything.",
                });
            }
        }

        foreach (var shorter in eligible.Where(i => !i.Unique && i.Origin == "c" && !reported.Contains(i.Name)))
        {
            var longer = eligible.FirstOrDefault(l =>
                !ReferenceEquals(l, shorter) && l.Columns.Count > shorter.Columns.Count && SameKeys(shorter.Columns, l.Columns.Take(shorter.Columns.Count).ToList()));
            if (longer is null)
            {
                continue;
            }

            observations.Add(new Observation
            {
                RuleId = PrefixIndex,
                Category = ObservationCategory.Index,
                Severity = ObservationSeverity.Consider,
                Subject = shorter.Name,
                Title = $"Index {shorter.Name} is a leading prefix of {longer.Name} on {table}",
                Explanation =
                    $"The key columns of {shorter.Name} ({string.Join(", ", shorter.Columns)}) are the first columns of " +
                    $"{longer.Name} ({string.Join(", ", longer.Columns)}). Lookups that use only those columns can usually be " +
                    $"served by {longer.Name}, so {shorter.Name} may add write cost without making queries faster.",
                Evidence = [$"{shorter.Name}: {shorter.Describe()}", $"{longer.Name}: {longer.Describe()}"],
                Caveat =
                    $"{shorter.Name} is smaller, so scans that read only its columns can be cheaper, and the planner may prefer it. " +
                    "Check the application's query plans (EXPLAIN QUERY PLAN) before changing anything.",
            });
        }
    }

    private static int Rank(IndexInfo index) => (index.Origin == "c" ? 0 : 2) + (index.Unique ? 1 : 0);

    private static bool SameKeys(IReadOnlyList<IndexColumn> a, IReadOnlyList<IndexColumn> b) =>
        a.Count == b.Count && a.Zip(b).All(p =>
            string.Equals(p.First.Name, p.Second.Name, StringComparison.OrdinalIgnoreCase) &&
            p.First.Descending == p.Second.Descending &&
            string.Equals(p.First.Collation, p.Second.Collation, StringComparison.OrdinalIgnoreCase));

    private static bool IsSupported(ForeignKeyDefinition fk, TableInfo child, IReadOnlyList<IndexInfo> indexes)
    {
        var columns = fk.ChildColumns;
        if (columns.Count == 0)
        {
            return true;
        }

        if (columns.Count == 1 && child.HasRowidAlias && child.PrimaryKey.Count == 1 &&
            string.Equals(child.PrimaryKey[0], columns[0], StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var wanted = new HashSet<string>(columns, StringComparer.OrdinalIgnoreCase);
        return indexes.Any(i => !i.Partial && i.Columns.Count >= columns.Count &&
                                wanted.SetEquals(i.Columns.Take(columns.Count).Select(c => c.Name)));
    }
}

namespace SqliteHealthStudio.Core.Comparison;

/// <summary>
/// Compares two normalized schemas. Pure and deterministic: objects are matched by name the way SQLite matches names (ASCII
/// case-insensitive), foreign keys and UNIQUE constraints by their columns and target, and the result is sorted.
/// </summary>
internal static class SchemaDiff
{
    private const string None = "(none)";

    public static List<SchemaDifference> Compare(SchemaSnapshot left, SchemaSnapshot right)
    {
        var diffs = new List<SchemaDifference>();
        Match(left.Tables, right.Tables, t => SqlNames.Key(t.Name),
            removed: t =>
            {
                diffs.Add(Removed(SchemaObjectType.Table, null, t.Name, t.Sql, $"Table {D(t.Name)} was removed{Contents(t)}."));
                CompareIndexes(diffs, t.Name, ExplicitIndexes(t), []);
            },
            added: t =>
            {
                diffs.Add(Added(SchemaObjectType.Table, null, t.Name, t.Sql, $"Table {D(t.Name)} was added{Contents(t)}."));
                CompareIndexes(diffs, t.Name, [], ExplicitIndexes(t));
            },
            both: (l, r) => CompareTable(diffs, l, r));

        Match(left.Views, right.Views, v => SqlNames.Key(v.Name),
            removed: v => diffs.Add(Removed(SchemaObjectType.View, null, v.Name, v.Sql, $"View {D(v.Name)} was removed.")),
            added: v => diffs.Add(Added(SchemaObjectType.View, null, v.Name, v.Sql, $"View {D(v.Name)} was added.")),
            both: (l, r) =>
            {
                var subject = $"View {D(r.Name)}";
                NameCase(diffs, SchemaObjectType.View, null, l.Name, r.Name, subject);
                Definition(diffs, SchemaObjectType.View, null, r.Name, l.Sql, r.Sql, subject);
            });

        Match(left.Triggers, right.Triggers, t => SqlNames.Key(t.Name),
            removed: t => diffs.Add(Removed(SchemaObjectType.Trigger, t.Table, t.Name, t.Sql, $"Trigger {D(t.Name)} on {D(t.Table)} was removed.")),
            added: t => diffs.Add(Added(SchemaObjectType.Trigger, t.Table, t.Name, t.Sql, $"Trigger {D(t.Name)} on {D(t.Table)} was added.")),
            both: (l, r) =>
            {
                var subject = $"Trigger {D(r.Name)} on {D(r.Table)}";
                NameCase(diffs, SchemaObjectType.Trigger, r.Table, l.Name, r.Name, subject);
                if (SqlNames.Key(l.Table) != SqlNames.Key(r.Table))
                {
                    diffs.Add(Changed(SchemaObjectType.Trigger, r.Table, r.Name, SchemaProperties.Table, l.Table, r.Table, subject));
                }

                Definition(diffs, SchemaObjectType.Trigger, r.Table, r.Name, l.Sql, r.Sql, subject);
            });

        return Sort(diffs);
    }

    private static void CompareTable(List<SchemaDifference> diffs, SchemaTable l, SchemaTable r)
    {
        var start = diffs.Count;
        var subject = $"Table {D(r.Name)}";
        NameCase(diffs, SchemaObjectType.Table, null, l.Name, r.Name, subject);
        if (l.Kind != r.Kind)
        {
            diffs.Add(Changed(SchemaObjectType.Table, null, r.Name, SchemaProperties.Kind, Kind(l.Kind), Kind(r.Kind), subject));
        }

        if (l.Kind == TableKind.Virtual || r.Kind == TableKind.Virtual)
        {
            // A virtual table's structure comes from its module; its CREATE statement is all the file records.
            Definition(diffs, SchemaObjectType.Table, null, r.Name, l.Sql, r.Sql, subject);
            CompareIndexes(diffs, r.Name, ExplicitIndexes(l), ExplicitIndexes(r));
            return;
        }

        if (l.WithoutRowid != r.WithoutRowid)
        {
            diffs.Add(Changed(SchemaObjectType.Table, null, r.Name, SchemaProperties.WithoutRowid, YesNo(l.WithoutRowid), YesNo(r.WithoutRowid), subject));
        }

        if (l.Strict != r.Strict)
        {
            diffs.Add(Changed(SchemaObjectType.Table, null, r.Name, SchemaProperties.Strict, YesNo(l.Strict), YesNo(r.Strict), subject));
        }

        if (!Keys(l.PrimaryKey).SequenceEqual(Keys(r.PrimaryKey), StringComparer.Ordinal))
        {
            diffs.Add(Changed(SchemaObjectType.Table, null, r.Name, SchemaProperties.PrimaryKey, Columns(l.PrimaryKey), Columns(r.PrimaryKey), subject));
        }

        Match(l.Columns, r.Columns, c => SqlNames.Key(c.Name),
            removed: c => diffs.Add(Removed(SchemaObjectType.Column, r.Name, c.Name, c.Describe(), $"Column {D(r.Name)}.{D(c.Name)} was removed.")),
            added: c => diffs.Add(Added(SchemaObjectType.Column, r.Name, c.Name, c.Describe(), $"Column {D(r.Name)}.{D(c.Name)} was added.")),
            both: (lc, rc) => CompareColumn(diffs, r.Name, lc, rc));

        var common = l.Columns.Select(c => SqlNames.Key(c.Name)).Intersect(r.Columns.Select(c => SqlNames.Key(c.Name)), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
        var leftOrder = l.Columns.Select(c => SqlNames.Key(c.Name)).Where(common.Contains);
        var rightOrder = r.Columns.Select(c => SqlNames.Key(c.Name)).Where(common.Contains);
        if (!leftOrder.SequenceEqual(rightOrder, StringComparer.Ordinal))
        {
            diffs.Add(Changed(SchemaObjectType.Table, null, r.Name, SchemaProperties.ColumnOrder,
                Columns(l.Columns.Select(c => c.Name).ToList()), Columns(r.Columns.Select(c => c.Name).ToList()), subject));
        }

        Match(Occurrences(l.ForeignKeys, ForeignKeyKey), Occurrences(r.ForeignKeys, ForeignKeyKey), f => f.Key,
            removed: f => diffs.Add(Removed(SchemaObjectType.ForeignKey, r.Name, f.Item.DisplayName, f.Item.Describe(),
                $"Foreign key on {D(r.Name)} {f.Item.DisplayName} was removed.")),
            added: f => diffs.Add(Added(SchemaObjectType.ForeignKey, r.Name, f.Item.DisplayName, f.Item.Describe(),
                $"Foreign key on {D(r.Name)} {f.Item.DisplayName} was added.")),
            both: (lf, rf) =>
            {
                var (a, b) = (lf.Item, rf.Item);
                var fkSubject = $"Foreign key on {D(r.Name)} {b.DisplayName}";
                foreach (var (property, x, y) in new[]
                         {
                             (SchemaProperties.OnUpdate, a.OnUpdate, b.OnUpdate), (SchemaProperties.OnDelete, a.OnDelete, b.OnDelete),
                             (SchemaProperties.Match, a.Match, b.Match),
                         })
                {
                    if (!string.Equals(x, y, StringComparison.OrdinalIgnoreCase))
                    {
                        diffs.Add(Changed(SchemaObjectType.ForeignKey, r.Name, b.DisplayName, property, x, y, fkSubject));
                    }
                }
            });

        // UNIQUE constraints have generated names (sqlite_autoindex_t_N); they are identified by their columns.
        Match(Occurrences(l.Indexes.Where(i => i.IsConstraint), ColumnsKey), Occurrences(r.Indexes.Where(i => i.IsConstraint), ColumnsKey), u => u.Key,
            removed: u => diffs.Add(Removed(SchemaObjectType.Index, r.Name, u.Item.DisplayName, u.Item.Describe(),
                $"{u.Item.DisplayName} constraint on {D(r.Name)} was removed.")),
            added: u => diffs.Add(Added(SchemaObjectType.Index, r.Name, u.Item.DisplayName, u.Item.Describe(),
                $"{u.Item.DisplayName} constraint on {D(r.Name)} was added.")),
            both: (_, _) => { });

        // CHECK constraints, column collations and generated column expressions are only visible in the CREATE TABLE text.
        if (diffs.Count == start)
        {
            Definition(diffs, SchemaObjectType.Table, null, r.Name, l.Sql, r.Sql, subject,
                "the CREATE TABLE text differs, but no column, key or constraint metadata does (for example a CHECK constraint, a collation, a generated column expression, or only formatting)");
        }

        CompareIndexes(diffs, r.Name, ExplicitIndexes(l), ExplicitIndexes(r));
    }

    private static void CompareColumn(List<SchemaDifference> diffs, string table, SchemaColumn l, SchemaColumn r)
    {
        var subject = $"Column {D(table)}.{D(r.Name)}";
        NameCase(diffs, SchemaObjectType.Column, table, l.Name, r.Name, subject);
        if (TypeKey(l.DeclaredType) != TypeKey(r.DeclaredType))
        {
            diffs.Add(Changed(SchemaObjectType.Column, table, r.Name, SchemaProperties.DeclaredType, OrNone(l.DeclaredType), OrNone(r.DeclaredType), subject));
        }

        if (l.NotNull != r.NotNull)
        {
            diffs.Add(Changed(SchemaObjectType.Column, table, r.Name, SchemaProperties.NotNull, YesNo(l.NotNull), YesNo(r.NotNull), subject));
        }

        if (SqlText.ComparisonKey(l.DefaultValue) != SqlText.ComparisonKey(r.DefaultValue) || (l.DefaultValue is null) != (r.DefaultValue is null))
        {
            diffs.Add(Changed(SchemaObjectType.Column, table, r.Name, SchemaProperties.DefaultValue, l.DefaultValue ?? None, r.DefaultValue ?? None, subject));
        }

        if (l.Generated != r.Generated)
        {
            diffs.Add(Changed(SchemaObjectType.Column, table, r.Name, SchemaProperties.Generated, Generated(l.Generated), Generated(r.Generated), subject));
        }
    }

    private static void CompareIndexes(List<SchemaDifference> diffs, string table, IReadOnlyList<SchemaIndex> left, IReadOnlyList<SchemaIndex> right) =>
        Match(left, right, i => SqlNames.Key(i.Name),
            removed: i => diffs.Add(Removed(SchemaObjectType.Index, i.Table, i.Name, i.Describe(), $"Index {D(i.Name)} on {D(i.Table)} was removed.")),
            added: i => diffs.Add(Added(SchemaObjectType.Index, i.Table, i.Name, i.Describe(), $"Index {D(i.Name)} on {D(i.Table)} was added.")),
            both: (l, r) =>
            {
                var start = diffs.Count;
                var subject = $"Index {D(r.Name)} on {D(table)}";
                NameCase(diffs, SchemaObjectType.Index, table, l.Name, r.Name, subject);
                if (l.Unique != r.Unique)
                {
                    diffs.Add(Changed(SchemaObjectType.Index, table, r.Name, SchemaProperties.Unique, YesNo(l.Unique), YesNo(r.Unique), subject));
                }

                if (ColumnsKey(l) != ColumnsKey(r))
                {
                    diffs.Add(Changed(SchemaObjectType.Index, table, r.Name, SchemaProperties.Columns, l.DescribeColumns(), r.DescribeColumns(), subject));
                }

                if (l.Partial != r.Partial)
                {
                    diffs.Add(Changed(SchemaObjectType.Index, table, r.Name, SchemaProperties.Partial, YesNo(l.Partial), YesNo(r.Partial), subject));
                }

                // Expressions and WHERE clauses are only visible in the CREATE INDEX text.
                if (diffs.Count == start || l.Partial || r.Partial || l.HasExpression || r.HasExpression)
                {
                    Definition(diffs, SchemaObjectType.Index, table, r.Name, l.Sql ?? "", r.Sql ?? "", subject);
                }
            });

    private static void NameCase(List<SchemaDifference> diffs, SchemaObjectType type, string? table, string left, string right, string subject)
    {
        if (!string.Equals(left, right, StringComparison.Ordinal))
        {
            diffs.Add(new SchemaDifference
            {
                Change = SchemaChange.Changed,
                ObjectType = type,
                Table = table,
                Name = right,
                Property = SchemaProperties.Name,
                Left = left,
                Right = right,
                Description = $"{subject}: name changed from {D(left)} to {D(right)} (letter case only; SQLite treats both as the same name).",
            });
        }
    }

    private static void Definition(
        List<SchemaDifference> diffs, SchemaObjectType type, string? table, string name, string left, string right, string subject, string? detail = null)
    {
        if (SqlText.ComparisonKey(left) != SqlText.ComparisonKey(right))
        {
            diffs.Add(new SchemaDifference
            {
                Change = SchemaChange.Changed,
                ObjectType = type,
                Table = table,
                Name = name,
                Property = SchemaProperties.Definition,
                Left = left,
                Right = right,
                Description = $"{subject}: definition changed" + (detail is null ? "." : $"; {detail}."),
            });
        }
    }

    private static SchemaDifference Added(SchemaObjectType type, string? table, string name, string definition, string description) => new()
    {
        Change = SchemaChange.Added,
        ObjectType = type,
        Table = table,
        Name = name,
        Right = definition,
        Description = description,
    };

    private static SchemaDifference Removed(SchemaObjectType type, string? table, string name, string definition, string description) => new()
    {
        Change = SchemaChange.Removed,
        ObjectType = type,
        Table = table,
        Name = name,
        Left = definition,
        Description = description,
    };

    private static SchemaDifference Changed(SchemaObjectType type, string? table, string name, string property, string left, string right, string subject) => new()
    {
        Change = SchemaChange.Changed,
        ObjectType = type,
        Table = table,
        Name = name,
        Property = property,
        Left = left,
        Right = right,
        Description = $"{subject}: {Label(property)} changed from {left} to {right}.",
    };

    private static string Label(string property) => property switch
    {
        SchemaProperties.WithoutRowid => "WITHOUT ROWID",
        SchemaProperties.Strict => "STRICT",
        SchemaProperties.PrimaryKey => "primary key",
        SchemaProperties.ColumnOrder => "column order",
        SchemaProperties.DeclaredType => "declared type",
        SchemaProperties.NotNull => "NOT NULL",
        SchemaProperties.DefaultValue => "default value",
        SchemaProperties.Unique => "UNIQUE",
        SchemaProperties.Columns => "key columns",
        SchemaProperties.Partial => "partial (WHERE clause)",
        SchemaProperties.OnUpdate => "ON UPDATE action",
        SchemaProperties.OnDelete => "ON DELETE action",
        SchemaProperties.Match => "MATCH",
        _ => property,
    };

    /// <summary>Pairs items with equal keys; keys must be unique within each list.</summary>
    private static void Match<T>(IEnumerable<T> left, IEnumerable<T> right, Func<T, string> key, Action<T> removed, Action<T> added, Action<T, T> both)
    {
        var l = left.ToDictionary(key, StringComparer.Ordinal);
        var r = right.ToDictionary(key, StringComparer.Ordinal);
        foreach (var k in l.Keys.Union(r.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var inLeft = l.TryGetValue(k, out var a);
            var inRight = r.TryGetValue(k, out var b);
            if (inLeft && inRight)
            {
                both(a!, b!);
            }
            else if (inLeft)
            {
                removed(a!);
            }
            else
            {
                added(b!);
            }
        }
    }

    /// <summary>Makes keys unique by numbering repeats (two identical foreign key clauses are legal).</summary>
    private static List<(string Key, T Item)> Occurrences<T>(IEnumerable<T> items, Func<T, string> key) =>
        items.GroupBy(key, StringComparer.Ordinal)
            .SelectMany(g => g.Select((item, n) => (g.Key + "#" + n.ToString(System.Globalization.CultureInfo.InvariantCulture), item)))
            .ToList();

    private static List<SchemaDifference> Sort(List<SchemaDifference> diffs) =>
        diffs.OrderBy(d => d.ObjectType)
            .ThenBy(d => d.Table ?? "", SqlNames.Comparer)
            .ThenBy(d => d.Name, SqlNames.Comparer)
            .ThenBy(d => d.Change switch { SchemaChange.Removed => 0, SchemaChange.Added => 1, _ => 2 })
            .ThenBy(d => d.Property is null ? -1 : IndexOf(d.Property))
            .ThenBy(d => d.Left ?? "", StringComparer.Ordinal)
            .ThenBy(d => d.Right ?? "", StringComparer.Ordinal)
            .ToList();

    private static int IndexOf(string property)
    {
        for (var i = 0; i < SchemaProperties.Order.Count; i++)
        {
            if (SchemaProperties.Order[i] == property)
            {
                return i;
            }
        }

        return SchemaProperties.Order.Count;
    }

    private static List<SchemaIndex> ExplicitIndexes(SchemaTable table) => table.Indexes.Where(i => !i.IsConstraint).ToList();

    private static string ForeignKeyKey(SchemaForeignKey f) =>
        string.Join(",", Keys(f.Columns)) + "|" + SqlNames.Key(f.ParentTable) + "|" + string.Join(",", Keys(f.ParentColumns));

    private static string ColumnsKey(SchemaIndex index) =>
        string.Join(",", index.Columns.Select(c => SqlNames.Key(c.Name) + (c.Descending ? " desc" : "") + " collate " + SqlNames.Key(c.Collation)));

    private static IEnumerable<string> Keys(IEnumerable<string> names) => names.Select(SqlNames.Key);

    private static string TypeKey(string type) => SqlNames.Key(SqlText.ComparisonKey(type));

    private static string Columns(IReadOnlyList<string> names) => names.Count == 0 ? None : "(" + string.Join(", ", names.Select(D)) + ")";

    private static string Contents(SchemaTable t) =>
        t.Kind == TableKind.Virtual
            ? " (virtual table)"
            : $" ({Plural(t.Columns.Count, "column")}" +
              (t.ForeignKeys.Count > 0 ? ", " + Plural(t.ForeignKeys.Count, "foreign key") : "") +
              (t.Indexes.Any(i => i.IsConstraint) ? ", " + Plural(t.Indexes.Count(i => i.IsConstraint), "UNIQUE constraint") : "") + ")";

    private static string Plural(int n, string singular, string? plural = null) =>
        n.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + (n == 1 ? singular : plural ?? singular + "s");

    private static string Kind(TableKind kind) => kind switch
    {
        TableKind.Virtual => "virtual table",
        TableKind.Shadow => "shadow table",
        _ => "table",
    };

    private static string Generated(ColumnGeneration generation) => generation switch
    {
        ColumnGeneration.Virtual => "generated (virtual)",
        ColumnGeneration.Stored => "generated (stored)",
        _ => "not generated",
    };

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static string OrNone(string value) => value.Length > 0 ? value : None;

    private static string D(string name) => SqlNames.Display(name);
}

using System.Diagnostics;
using System.Globalization;

namespace SqliteHealthStudio.Core.Comparison;

/// <summary>
/// Compares the schemas of two SQLite databases without modifying either. Each file is opened with the same read-only
/// session as an inspection (<c>mode=ro</c>, <c>query_only</c>, authorizer, statement allowlist), its schema is read from
/// sqlite_schema and metadata PRAGMAs in one read transaction, and the two normalized schemas are compared in memory.
/// Nothing is generated or applied: the result describes differences, it is not a migration.
/// Thread-safe; each call opens its own connections.
/// </summary>
public sealed class SchemaComparer
{
    private readonly TimeProvider _timeProvider;

    public SchemaComparer(TimeProvider? timeProvider = null) => _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>Runs <see cref="Compare"/> on a thread-pool thread. Never throws for database problems.</summary>
    public Task<SchemaComparison> CompareAsync(
        string leftPath, string rightPath, SchemaComparisonOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leftPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightPath);
        options ??= SchemaComparisonOptions.Default;
        options.Validate();
        return Task.Run(() => Compare(leftPath, rightPath, options, cancellationToken), CancellationToken.None);
    }

    /// <summary>
    /// Compares <paramref name="leftPath"/> (before) with <paramref name="rightPath"/> (after). Files that cannot be read are
    /// reported in the result, with <see cref="ComparisonStatus.Unreadable"/> or <see cref="ComparisonStatus.Incomplete"/>
    /// and no differences, rather than as exceptions.
    /// </summary>
    public SchemaComparison Compare(
        string leftPath, string rightPath, SchemaComparisonOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leftPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rightPath);
        options ??= SchemaComparisonOptions.Default;
        options.Validate();

        var comparedAt = _timeProvider.GetUtcNow();
        var watch = Stopwatch.StartNew();
        var (left, leftSchema) = SchemaReader.Read(leftPath, options, cancellationToken);
        var (right, rightSchema) = SchemaReader.Read(rightPath, options, cancellationToken);

        var notices = new List<Notice>
        {
            new("SCHEMA-ONLY", NoticeSeverity.Info, "Schema only",
                "Only the schemas are compared: table contents, row counts, planner statistics and SQLite's internal sqlite_ " +
                "objects are not. Views and triggers are compared by their CREATE statements as stored in sqlite_schema (whitespace " +
                "and comments ignored); they are never run. Renamed objects appear as removed and added. No migration is generated."),
        };
        if (left.FullPath is not null && right.FullPath is not null && string.Equals(left.FullPath, right.FullPath, PathComparison))
        {
            notices.Add(new Notice("SAME-FILE", NoticeSeverity.Warning, "Same file on both sides",
                "Both sides are the same file, so the schemas can only differ if the file changed between the two reads."));
        }

        var cancelled = left.Status == CheckStatus.Cancelled || right.Status == CheckStatus.Cancelled;
        var sorted = notices.OrderByDescending(n => n.Severity).ThenBy(n => n.Code, StringComparer.Ordinal).ToList();
        if (leftSchema is null || rightSchema is null)
        {
            var failed = new[] { ("left", left), ("right", right) }.Where(s => s.Item2.Status != CheckStatus.Ok).ToList();
            var onlyLimits = failed.All(s => s.Item2.Status is CheckStatus.Cancelled or CheckStatus.TimedOut);
            return new SchemaComparison
            {
                ToolVersion = DatabaseInspector.ToolVersion,
                ComparedAt = comparedAt,
                Status = onlyLimits ? ComparisonStatus.Incomplete : ComparisonStatus.Unreadable,
                Summary = (cancelled ? "Cancelled. " : "") + "No differences are reported because " +
                          string.Join(" and ", failed.Select(s => $"the {s.Item1} database ({s.Item2.FileName}) could not be read completely")) + ".",
                Cancelled = cancelled,
                ElapsedMs = watch.ElapsedMilliseconds,
                Left = left,
                Right = right,
                Counts = new DifferenceCounts(0, 0, 0),
                Differences = [],
                Notices = sorted,
                Limits = options.ToLimits(),
            };
        }

        var differences = SchemaDiff.Compare(leftSchema, rightSchema);
        var counts = new DifferenceCounts(
            differences.Count(d => d.Change == SchemaChange.Added),
            differences.Count(d => d.Change == SchemaChange.Removed),
            differences.Count(d => d.Change == SchemaChange.Changed));
        return new SchemaComparison
        {
            ToolVersion = DatabaseInspector.ToolVersion,
            ComparedAt = comparedAt,
            Status = differences.Count == 0 ? ComparisonStatus.Identical : ComparisonStatus.Different,
            Summary = differences.Count == 0
                ? $"The schemas are identical: {Plural(right.TableCount, "table")}, {Plural(right.IndexCount, "index", "indexes")}, " +
                  $"{Plural(right.ViewCount, "view")} and {Plural(right.TriggerCount, "trigger")}."
                : $"{Plural(differences.Count, "difference")}: {counts.Added} added, {counts.Removed} removed, {counts.Changed} changed.",
            Cancelled = false,
            ElapsedMs = watch.ElapsedMilliseconds,
            Left = left,
            Right = right,
            Counts = counts,
            Differences = differences,
            Notices = sorted,
            Limits = options.ToLimits(),
        };
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string Plural(int n, string singular, string? plural = null) =>
        n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? singular : plural ?? singular + "s");
}

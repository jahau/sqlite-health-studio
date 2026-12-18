using System.Globalization;
using System.Text;
using SqliteHealthStudio.Core;
using SqliteHealthStudio.Core.Comparison;

namespace SqliteHealthStudio.Reports;

/// <summary>
/// A plain-text schema comparison for terminals, CI logs and diffs: differences grouped by object type, one line each, with
/// the definition or old and new SQL indented below where it does not fit in the sentence. Control characters are escaped.
/// </summary>
public static class SchemaComparisonTextWriter
{
    public static string Render(SchemaComparison comparison, ReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        options ??= ReportOptions.Default;
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(TextReportWriter.Clean(text)).Append('\n');

        var version = comparison.Left.SqliteVersion ?? comparison.Right.SqliteVersion;
        Line($"sqlite-health-studio {comparison.ToolVersion}" + (version is null ? "" : $" (SQLite {version})"));
        Line("Schema comparison (read-only; schemas only, no row values)");
        Line("Left:   " + Describe(comparison.Left, options));
        Line("Right:  " + Describe(comparison.Right, options));
        Line($"Status: {Format.Status(comparison.Status)}");
        Line(comparison.Summary);

        foreach (var group in comparison.Differences.GroupBy(d => d.ObjectType))
        {
            Line();
            Line(SectionTitle(group.Key));
            foreach (var d in group)
            {
                Line($"  {Symbol(d.Change)} {d.Description}");
                if (d.Change == SchemaChange.Removed && d.Left is not null)
                {
                    Line("      " + d.Left);
                }
                else if (d.Change == SchemaChange.Added && d.Right is not null)
                {
                    Line("      " + d.Right);
                }
                else if (d.Property == SchemaProperties.Definition)
                {
                    Line("      - " + d.Left);
                    Line("      + " + d.Right);
                }
            }
        }

        var notices = comparison.Notices.Select(n => (Side: "", Notice: n))
            .Concat(comparison.Left.Notices.Select(n => (Side: "left: ", Notice: n)))
            .Concat(comparison.Right.Notices.Select(n => (Side: "right: ", Notice: n)))
            .ToList();
        if (notices.Count > 0)
        {
            Line();
            Line("Notes");
            foreach (var (side, n) in notices)
            {
                Line($"  [{(n.Severity == NoticeSeverity.Warning ? "warning" : "note")}] {side}{n.Title}");
            }
        }

        return sb.ToString();
    }

    /// <summary>The heading of a group of differences in the text and in the app.</summary>
    public static string SectionTitle(SchemaObjectType type) => type switch
    {
        SchemaObjectType.Table => "Tables",
        SchemaObjectType.Column => "Columns",
        SchemaObjectType.Index => "Indexes and UNIQUE constraints",
        SchemaObjectType.ForeignKey => "Foreign keys",
        SchemaObjectType.View => "Views",
        SchemaObjectType.Trigger => "Triggers",
        _ => type.ToString(),
    };

    private static string Symbol(SchemaChange change) => change switch
    {
        SchemaChange.Added => "+",
        SchemaChange.Removed => "-",
        _ => "~",
    };

    private static string Describe(ComparedDatabase db, ReportOptions options)
    {
        var name = options.IncludeFullPath && db.FullPath is not null ? db.FullPath : db.FileName;
        var text = $"{name} ({Format.Bytes(db.SizeBytes)})";
        return db.Status == CheckStatus.Ok
            ? text + $": {Count(db.TableCount, "table")}, {Count(db.IndexCount, "index", "indexes")}, {Count(db.ViewCount, "view")}, " +
              $"{Count(db.TriggerCount, "trigger")}" + (db.JournalMode is { } mode ? $"; journal mode {mode}" : "")
            : text + $": {Format.Status(db.Status)}. {db.Message}";
    }

    private static string Count(int n, string singular, string? plural = null) =>
        n.ToString(CultureInfo.InvariantCulture) + " " + (n == 1 ? singular : plural ?? singular + "s");
}

using System.Globalization;
using System.Net;
using System.Text;
using SqliteHealthStudio.Core;

namespace SqliteHealthStudio.Reports;

/// <summary>
/// Writes a single self-contained HTML file: inline CSS, no scripts, no external requests (enforced by a
/// Content-Security-Policy), every value HTML-escaped.
/// </summary>
public static class HtmlReportWriter
{
    private const string Css = """
        :root{color-scheme:light dark;--bg:#fff;--fg:#1b1f24;--muted:#59636e;--line:#d1d9e0;--card:#f6f8fa;--ok:#1a7f37;--warn:#9a6700;--bad:#cf222e;--info:#0969da;--bar:#0969da}
        @media (prefers-color-scheme:dark){:root{--bg:#0d1117;--fg:#e6edf3;--muted:#9198a1;--line:#3d444d;--card:#151b23;--ok:#3fb950;--warn:#d29922;--bad:#f85149;--info:#4493f8;--bar:#4493f8}}
        *{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--fg);font:15px/1.5 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif}
        main{max-width:1100px;margin:0 auto;padding:24px}h1{font-size:1.6rem;margin:0 0 4px}h2{font-size:1.2rem;margin:32px 0 8px;padding-bottom:4px;border-bottom:1px solid var(--line)}
        h3{font-size:1rem;margin:16px 0 4px}p{margin:6px 0}.muted{color:var(--muted)}code{font:13px ui-monospace,SFMono-Regular,Consolas,monospace;overflow-wrap:anywhere}
        table{border-collapse:collapse;width:100%;margin:8px 0;font-size:14px}th,td{border-bottom:1px solid var(--line);padding:4px 8px;text-align:left;vertical-align:top}
        th{color:var(--muted);font-weight:600}td.n,th.n{text-align:right;font-variant-numeric:tabular-nums}
        .badge{display:inline-block;border-radius:999px;padding:1px 10px;font-size:13px;font-weight:600;border:1px solid currentColor}
        .ok{color:var(--ok)}.warning,.timed_out,.cancelled,.incomplete,.attention,.consider{color:var(--warn)}.problem,.problems,.failed,.unreadable{color:var(--bad)}.info,.skipped,.not_supported{color:var(--info)}.healthy{color:var(--ok)}
        .card{background:var(--card);border:1px solid var(--line);border-radius:8px;padding:12px 16px;margin:10px 0}
        .grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(240px,1fr));gap:10px}.grid .card{margin:0}.k{color:var(--muted);font-size:13px}.v{font-size:1.05rem;font-weight:600}
        .bar{height:8px;background:var(--line);border-radius:4px;min-width:80px}.bar>span{display:block;height:8px;border-radius:4px;background:var(--bar)}
        ul,ol{margin:4px 0;padding-left:22px}footer{margin-top:40px;color:var(--muted);font-size:13px}
        """;

    public static string Render(InspectionReport report, ReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        options ??= ReportOptions.Default;
        var h = new HtmlBuilder();
        h.Raw("<!DOCTYPE html>\n<html lang=\"en\">\n<head>\n<meta charset=\"utf-8\">\n");
        h.Raw("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src 'none'\">\n");
        h.Raw("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n<meta name=\"referrer\" content=\"no-referrer\">\n");
        h.Raw("<title>").Text("SQLite health report: " + report.File.FileName).Raw("</title>\n<style>\n").Raw(Css).Raw("\n</style>\n</head>\n<body>\n<main>\n");

        Header(h, report, options);
        Overview(h, report);
        Notices(h, report);
        Integrity(h, report, options);
        ForeignKeys(h, report, options);
        Tables(h, report);
        Storage(h, report, options);
        Observations(h, report);
        Limits(h, report);

        h.Raw("<footer>Read-only inspection by sqlite-health-studio ").Text(report.ToolVersion)
            .Raw(". The database was opened read-only and nothing in it was changed. This report contains schema names, counts and statistics; it contains no row values.</footer>\n");
        h.Raw("</main>\n</body>\n</html>\n");
        return h.ToString();
    }

    private static void Header(HtmlBuilder h, InspectionReport r, ReportOptions o)
    {
        h.Raw("<header>\n<h1>SQLite health report: <code>").Text(r.File.FileName).Raw("</code></h1>\n<p>");
        Badge(h, Slug(r.Status), Format.Status(r.Status));
        h.Raw(" ").Text(r.Summary).Raw("</p>\n<p class=\"muted\">");
        if (o.IncludeFullPath && r.File.FullPath is not null)
        {
            h.Text("Path: ").Raw("<code>").Text(r.File.FullPath).Raw("</code> · ");
        }

        if (o.IncludeTimestamp && r.InspectedAt is { } at)
        {
            h.Text("Inspected " + at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture) + " · ");
        }

        h.Text("sqlite-health-studio " + r.ToolVersion);
        if (r.Engine is not null)
        {
            h.Text(" · SQLite " + r.Engine.Version);
        }

        if (o.IncludeTimings)
        {
            h.Text(" · " + Format.Duration(r.ElapsedMs));
        }

        h.Raw("</p>\n</header>\n");
    }

    private static void Overview(HtmlBuilder h, InspectionReport r)
    {
        h.Raw("<h2 id=\"overview\">Overview</h2>\n<div class=\"grid\">\n");
        Card(h, "Opening", Format.Status(r.Open.Status), Slug(r.Open.Status), r.Open.Message);
        Card(h, "Integrity", Format.Status(r.Integrity.Status), Slug(r.Integrity.Status), r.Integrity.Message);
        Card(h, "Foreign keys", Format.Status(r.ForeignKeys.Status), Slug(r.ForeignKeys.Status), r.ForeignKeys.Message);
        Card(h, "Schema", $"{r.Schema.Tables.Count(t => t.Kind == TableKind.Table)} tables, {r.Schema.Indexes.Count} indexes", Slug(r.Schema.Status), r.Schema.Message);
        Card(h, "File size", Format.Bytes(r.File.SizeBytes), null,
            r.File.Wal.Exists ? $"-wal file: {Format.Bytes(r.File.Wal.SizeBytes)}" : "No -wal file");
        if (r.Settings is { } s)
        {
            Card(h, "Pages", $"{Format.Number(s.PageCount)} × {Format.Number(s.PageSize)} bytes", null,
                $"{Format.Number(s.FreelistCount)} free" + (r.Storage.FreelistRatio is { } ratio ? $" ({Format.Percent(ratio)})" : ""));
            Card(h, "Journal mode", s.JournalMode, null, $"auto_vacuum {s.AutoVacuum}, encoding {s.Encoding}");
            Card(h, "Versions", $"user_version {s.UserVersion}", null,
                $"application_id {s.ApplicationId}, schema_version {s.SchemaVersion}" +
                (r.Header is { } hd ? $", last written by SQLite {HeaderReader.FormatVersionNumber(hd.WriterSqliteVersionNumber)}" : ""));
        }

        Card(h, "Observations", r.Observations.Count.ToString(CultureInfo.InvariantCulture), r.Observations.Count > 0 ? "consider" : "ok",
            $"{r.Observations.Count(o => o.Severity == ObservationSeverity.Consider)} worth reviewing");
        h.Raw("</div>\n");
    }

    private static void Notices(HtmlBuilder h, InspectionReport r)
    {
        if (r.Notices.Count == 0)
        {
            return;
        }

        h.Raw("<h2 id=\"notices\">Notes on this inspection</h2>\n");
        foreach (var n in r.Notices)
        {
            h.Raw("<div class=\"card\"><h3>");
            Badge(h, n.Severity == NoticeSeverity.Warning ? "warning" : "info", n.Severity == NoticeSeverity.Warning ? "Warning" : "Note");
            h.Raw(" ").Text(n.Title).Raw("</h3><p>").Text(n.Text).Raw("</p></div>\n");
        }
    }

    private static void Integrity(HtmlBuilder h, InspectionReport r, ReportOptions o)
    {
        var i = r.Integrity;
        h.Raw("<h2 id=\"integrity\">Integrity</h2>\n<p>");
        Badge(h, Slug(i.Status), Format.Status(i.Status));
        h.Raw(" ").Text($"{(i.Mode == IntegrityCheckMode.Quick ? "PRAGMA quick_check" : i.Mode == IntegrityCheckMode.Full ? "PRAGMA integrity_check" : "No check")}" +
                        $" (at most {i.MaxErrors} messages){(o.IncludeTimings && i.ElapsedMs > 0 ? ", " + Format.Duration(i.ElapsedMs) : "")}: ")
            .Text(i.Message).Raw("</p>\n");
        if (i.Messages.Count > 0)
        {
            h.Raw("<ol>\n");
            foreach (var m in i.Messages)
            {
                h.Raw("<li><code>").Text(m).Raw("</code></li>\n");
            }

            h.Raw("</ol>\n");
        }
    }

    private static void ForeignKeys(HtmlBuilder h, InspectionReport r, ReportOptions o)
    {
        var f = r.ForeignKeys;
        h.Raw("<h2 id=\"foreign-keys\">Foreign keys</h2>\n<p>");
        Badge(h, Slug(f.Status), Format.Status(f.Status));
        h.Raw(" ").Text(f.Message + (o.IncludeTimings && f.ElapsedMs > 0 ? " (" + Format.Duration(f.ElapsedMs) + ")" : "")).Raw("</p>\n");
        if (f.Violations.Count > 0)
        {
            h.Raw("<h3>Violations</h3>\n<p class=\"muted\">Counts of child rows whose key has no matching parent row. Row values and rowids are not included.</p>\n");
            h.Raw("<table><thead><tr><th>Child table</th><th>Parent table</th><th class=\"n\">Foreign key id</th><th class=\"n\">Rows</th></tr></thead><tbody>\n");
            foreach (var v in f.Violations)
            {
                h.Raw("<tr><td><code>").Text(v.Table).Raw("</code></td><td><code>").Text(v.ParentTable).Raw("</code></td><td class=\"n\">")
                    .Text(v.ForeignKeyId.ToString(CultureInfo.InvariantCulture)).Raw("</td><td class=\"n\">")
                    .Text(Format.Number(v.Count) + (v.Truncated ? "+" : "")).Raw("</td></tr>\n");
            }

            h.Raw("</tbody></table>\n");
        }

        if (f.DefinitionErrors.Count > 0)
        {
            h.Raw("<h3>Definitions that cannot be checked</h3>\n<ul>\n");
            foreach (var e in f.DefinitionErrors)
            {
                h.Raw("<li><code>").Text(e.Table).Raw("</code>: ").Text(e.Message).Raw("</li>\n");
            }

            h.Raw("</ul>\n");
        }

        if (f.Definitions.Count > 0)
        {
            h.Raw("<h3>Definitions</h3>\n<table><thead><tr><th>Definition</th><th>On update</th><th>On delete</th></tr></thead><tbody>\n");
            foreach (var d in f.Definitions)
            {
                h.Raw("<tr><td><code>").Text(d.Describe()).Raw("</code></td><td>").Text(d.OnUpdate).Raw("</td><td>").Text(d.OnDelete).Raw("</td></tr>\n");
            }

            h.Raw("</tbody></table>\n");
        }
    }

    private static void Tables(HtmlBuilder h, InspectionReport r)
    {
        var s = r.Schema;
        h.Raw("<h2 id=\"tables\">Tables and indexes</h2>\n<p>");
        Badge(h, Slug(s.Status), Format.Status(s.Status));
        h.Raw(" ").Text(s.Message).Raw("</p>\n");
        if (s.Tables.Count > 0)
        {
            h.Raw("<table><thead><tr><th>Table</th><th>Kind</th><th class=\"n\">Rows</th><th class=\"n\">Columns</th><th>Primary key</th><th>Flags</th>" +
                  "<th class=\"n\">Indexes</th><th class=\"n\">Foreign keys</th><th class=\"n\">Size</th></tr></thead><tbody>\n");
            foreach (var t in s.Tables)
            {
                var flags = new List<string>();
                if (t.WithoutRowid)
                {
                    flags.Add("WITHOUT ROWID");
                }

                if (t.Strict)
                {
                    flags.Add("STRICT");
                }

                if (t.HasRowidAlias)
                {
                    flags.Add("rowid alias");
                }

                h.Raw("<tr><td><code>").Text(t.Name).Raw("</code>");
                if (t.Error is not null)
                {
                    h.Raw("<br><span class=\"failed\">").Text(t.Error).Raw("</span>");
                }

                h.Raw("</td><td>").Text(t.Kind.ToString().ToLowerInvariant()).Raw("</td><td class=\"n\">").Text(RowCount(t))
                    .Raw("</td><td class=\"n\">").Text(t.ColumnCount?.ToString(CultureInfo.InvariantCulture) ?? "–")
                    .Raw("</td><td>").Text(t.PrimaryKey.Count > 0 ? string.Join(", ", t.PrimaryKey) : "–")
                    .Raw("</td><td>").Text(string.Join(", ", flags))
                    .Raw("</td><td class=\"n\">").Text(t.IndexCount.ToString(CultureInfo.InvariantCulture))
                    .Raw("</td><td class=\"n\">").Text(t.ForeignKeyCount.ToString(CultureInfo.InvariantCulture))
                    .Raw("</td><td class=\"n\">").Text(t.SizeBytes is { } b ? Format.Bytes(b) : "–").Raw("</td></tr>\n");
            }

            h.Raw("</tbody></table>\n");
        }

        if (s.Indexes.Count > 0)
        {
            h.Raw("<h3>Indexes</h3>\n<table><thead><tr><th>Index</th><th>Table</th><th>Key columns</th><th>Kind</th><th class=\"n\">Size</th></tr></thead><tbody>\n");
            foreach (var i in s.Indexes)
            {
                var kind = (i.Unique ? "unique" : "non-unique") + (i.Origin switch { "pk" => ", primary key", "u" => ", UNIQUE constraint", _ => "" }) + (i.Partial ? ", partial" : "");
                h.Raw("<tr><td><code>").Text(i.Name).Raw("</code></td><td><code>").Text(i.Table).Raw("</code></td><td><code>")
                    .Text(string.Join(", ", i.Columns)).Raw("</code></td><td>").Text(kind).Raw("</td><td class=\"n\">")
                    .Text(i.SizeBytes is { } b ? Format.Bytes(b) : "–").Raw("</td></tr>\n");
            }

            h.Raw("</tbody></table>\n");
        }
    }

    private static void Storage(HtmlBuilder h, InspectionReport r, ReportOptions o)
    {
        var s = r.Storage;
        h.Raw("<h2 id=\"storage\">Pages and size</h2>\n<p>");
        Badge(h, Slug(s.Status), Format.Status(s.Status));
        h.Raw(" ").Text(s.Message).Raw("</p>\n");
        var b = s.Breakdown;
        h.Raw("<h3>Size by table and index</h3>\n<p>");
        Badge(h, Slug(b.Status), Format.Status(b.Status));
        h.Raw(" ").Text(b.Message + (o.IncludeTimings && b.ElapsedMs > 0 ? " (" + Format.Duration(b.ElapsedMs) + ")" : "")).Raw("</p>\n");
        if (b.Objects.Count > 0)
        {
            var total = Math.Max(1, b.Objects.Sum(x => x.Bytes));
            h.Raw("<table><thead><tr><th>Object</th><th>Kind</th><th class=\"n\">Pages</th><th class=\"n\">Size</th><th class=\"n\">Unused</th><th>Share</th></tr></thead><tbody>\n");
            foreach (var x in b.Objects)
            {
                var share = (double)x.Bytes / total;
                h.Raw("<tr><td><code>").Text(x.Name).Raw("</code>").Text(x.Kind == "index" && x.Table is not null ? " on " + x.Table : "")
                    .Raw("</td><td>").Text(x.Kind).Raw("</td><td class=\"n\">").Text(Format.Number(x.Pages))
                    .Raw("</td><td class=\"n\">").Text(Format.Bytes(x.Bytes)).Raw("</td><td class=\"n\">").Text(Format.Bytes(x.UnusedBytes))
                    .Raw("</td><td><div class=\"bar\"><span style=\"width:")
                    .Raw(Math.Round(share * 100, 1).ToString("0.0", CultureInfo.InvariantCulture)).Raw("%\"></span></div></td></tr>\n");
            }

            h.Raw("</tbody></table>\n");
            if (b.UnattributedPages is { } un)
            {
                h.Raw("<p class=\"muted\">").Text($"{Format.Number(un)} page(s) belong to no table or index (freelist, pointer-map and lock-byte pages).").Raw("</p>\n");
            }
        }
    }

    private static void Observations(HtmlBuilder h, InspectionReport r)
    {
        h.Raw("<h2 id=\"observations\">Observations</h2>\n");
        if (r.Observations.Count == 0)
        {
            h.Raw("<p>No observations.</p>\n");
            return;
        }

        h.Raw("<p class=\"muted\">Each observation names the rule that produced it and the evidence it used. They are prompts for a review by someone who knows the application's queries, not instructions; this tool never changes the database.</p>\n");
        foreach (var o in r.Observations)
        {
            h.Raw("<div class=\"card\"><h3>");
            Badge(h, o.Severity == ObservationSeverity.Consider ? "consider" : "info", o.Severity == ObservationSeverity.Consider ? "Consider" : "Info");
            h.Raw(" ").Text(o.Title).Raw("</h3><p class=\"muted\"><code>").Text(o.RuleId).Raw("</code> · ").Text(o.Category == ObservationCategory.ForeignKey ? "Foreign key" : o.Category.ToString())
                .Raw("</p><p>").Text(o.Explanation).Raw("</p><ul>\n");
            foreach (var e in o.Evidence)
            {
                h.Raw("<li><code>").Text(e).Raw("</code></li>\n");
            }

            h.Raw("</ul><p class=\"muted\">").Text("Caveat: " + o.Caveat).Raw("</p></div>\n");
        }
    }

    private static void Limits(HtmlBuilder h, InspectionReport r)
    {
        var l = r.Limits;
        h.Raw("<h2 id=\"limits\">Limits used</h2>\n<table><tbody>\n");
        Row(h, "Integrity check", $"{l.IntegrityCheck.ToString().ToLowerInvariant()}, at most {l.MaxIntegrityErrors} messages, {l.IntegrityTimeLimitSeconds.ToString(CultureInfo.InvariantCulture)} s");
        Row(h, "Row counts", l.CountRows ? $"on, {l.RowCountTimeLimitSeconds.ToString(CultureInfo.InvariantCulture)} s in total" : "off");
        Row(h, "Foreign key check", $"at most {Format.Number(l.MaxForeignKeyViolationsPerTable)} rows per table, {l.ForeignKeyTimeLimitSeconds.ToString(CultureInfo.InvariantCulture)} s");
        Row(h, "Size breakdown (dbstat)", l.SizeBreakdown ? $"on, {l.SizeBreakdownTimeLimitSeconds.ToString(CultureInfo.InvariantCulture)} s" : "off");
        Row(h, "Busy timeout", $"{l.BusyTimeoutSeconds.ToString(CultureInfo.InvariantCulture)} s");
        Row(h, "Consistent snapshot", l.ConsistentSnapshot ? "yes" : "no");
        Row(h, "Immutable", l.Immutable ? "yes" : "no");
        h.Raw("</tbody></table>\n");
    }

    private static void Row(HtmlBuilder h, string key, string value) =>
        h.Raw("<tr><th>").Text(key).Raw("</th><td>").Text(value).Raw("</td></tr>\n");

    private static void Card(HtmlBuilder h, string key, string value, string? cssClass, string detail)
    {
        h.Raw("<div class=\"card\"><div class=\"k\">").Text(key).Raw("</div><div class=\"v");
        if (cssClass is not null)
        {
            h.Raw(" ").Raw(cssClass);
        }

        h.Raw("\">").Text(value).Raw("</div><div class=\"muted\">").Text(detail).Raw("</div></div>\n");
    }

    private static void Badge(HtmlBuilder h, string cssClass, string text) =>
        h.Raw("<span class=\"badge ").Raw(cssClass).Raw("\">").Text(text).Raw("</span>");

    private static string RowCount(TableInfo t) => t.RowCountState switch
    {
        RowCountState.Counted => Format.Number(t.RowCount ?? 0),
        RowCountState.NotRequested => "not counted",
        RowCountState.NotApplicable => "–",
        RowCountState.TimedOut => "time limit",
        RowCountState.Cancelled => "cancelled",
        _ => "failed",
    };

    // Class names come from enum names only, never from database content.
    private static string Slug(CheckStatus status) => status switch
    {
        CheckStatus.Ok => "ok",
        CheckStatus.Info => "info",
        CheckStatus.Warning => "warning",
        CheckStatus.Problem => "problem",
        CheckStatus.Skipped => "skipped",
        CheckStatus.NotSupported => "not_supported",
        CheckStatus.TimedOut => "timed_out",
        CheckStatus.Cancelled => "cancelled",
        _ => "failed",
    };

    private static string Slug(OverallStatus status) => status switch
    {
        OverallStatus.Healthy => "healthy",
        OverallStatus.Attention => "attention",
        OverallStatus.Problems => "problems",
        OverallStatus.Incomplete => "incomplete",
        _ => "unreadable",
    };

    private sealed class HtmlBuilder
    {
        private readonly StringBuilder _sb = new();

        public HtmlBuilder Raw(string html)
        {
            _sb.Append(html);
            return this;
        }

        public HtmlBuilder Text(string text)
        {
            _sb.Append(WebUtility.HtmlEncode(text));
            return this;
        }

        public override string ToString() => _sb.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}

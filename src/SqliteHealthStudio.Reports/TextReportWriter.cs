using System.Globalization;
using System.Text;
using SqliteHealthStudio.Core;

namespace SqliteHealthStudio.Reports;

/// <summary>A short plain-text summary for terminals and CI logs. Control characters in names are escaped.</summary>
public static class TextReportWriter
{
    public static string Render(InspectionReport report, ReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        options ??= ReportOptions.Default;
        var sb = new StringBuilder();
        void Line(string text = "") => sb.Append(Clean(text)).Append('\n');

        Line($"sqlite-health-studio {report.ToolVersion}" + (report.Engine is { } e ? $" (SQLite {e.Version})" : ""));
        Line($"File: {(options.IncludeFullPath && report.File.FullPath is not null ? report.File.FullPath : report.File.FileName)} ({Format.Bytes(report.File.SizeBytes)})");
        Line($"Status: {Format.Status(report.Status)}");
        Line(report.Summary);
        Line();
        Line($"  open          {Format.Status(report.Open.Status),-18} {report.Open.Message}");
        Line($"  integrity     {Format.Status(report.Integrity.Status),-18} {report.Integrity.Message}");
        foreach (var m in report.Integrity.Messages.Take(20))
        {
            Line($"                  - {m}");
        }

        if (report.Integrity.Messages.Count > 20)
        {
            Line($"                  ... {report.Integrity.Messages.Count - 20} more in the JSON or HTML report");
        }

        Line($"  foreign keys  {Format.Status(report.ForeignKeys.Status),-18} {report.ForeignKeys.Message}");
        foreach (var v in report.ForeignKeys.Violations)
        {
            Line($"                  - {v.Table} -> {v.ParentTable} (fk {v.ForeignKeyId.ToString(CultureInfo.InvariantCulture)}): {Format.Number(v.Count)}{(v.Truncated ? "+" : "")} row(s)");
        }

        foreach (var d in report.ForeignKeys.DefinitionErrors)
        {
            Line($"                  - {d.Table}: {d.Message}");
        }

        Line($"  schema        {Format.Status(report.Schema.Status),-18} {report.Schema.Message}");
        Line($"  storage       {Format.Status(report.Storage.Status),-18} {report.Storage.Message}");
        Line($"  size by table {Format.Status(report.Storage.Breakdown.Status),-18} {report.Storage.Breakdown.Message}");

        if (report.Observations.Count > 0)
        {
            Line();
            Line("Observations");
            foreach (var o in report.Observations)
            {
                Line($"  [{(o.Severity == ObservationSeverity.Consider ? "consider" : "info")}] {o.RuleId} {o.Title}");
            }
        }

        if (report.Notices.Count > 0)
        {
            Line();
            Line("Notes");
            foreach (var n in report.Notices)
            {
                Line($"  [{(n.Severity == NoticeSeverity.Warning ? "warning" : "note")}] {n.Title}");
            }
        }

        return sb.ToString();
    }

    internal static string Clean(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsControl(c) || c is '‪' or '‫' or '‬' or '‭' or '‮' or '⁦' or '⁧' or '⁨' or '⁩')
            {
                sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}

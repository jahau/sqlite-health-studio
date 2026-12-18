using System.Globalization;
using SqliteHealthStudio.Core;

namespace SqliteHealthStudio.App.ViewModels;

/// <summary>Visual tone of a value: ok, info, warn, bad or neutral. Mapped to colours by <see cref="Views.ToneBrushConverter"/>.</summary>
public static class Tone
{
    public const string Ok = "ok";
    public const string Info = "info";
    public const string Warn = "warn";
    public const string Bad = "bad";
    public const string Neutral = "neutral";

    public static string Of(CheckStatus status) => status switch
    {
        CheckStatus.Ok => Ok,
        CheckStatus.Info or CheckStatus.Skipped or CheckStatus.NotSupported => Info,
        CheckStatus.Warning or CheckStatus.TimedOut or CheckStatus.Cancelled => Warn,
        _ => Bad,
    };

    public static string Of(OverallStatus status) => status switch
    {
        OverallStatus.Healthy => Ok,
        OverallStatus.Attention or OverallStatus.Incomplete => Warn,
        _ => Bad,
    };

    public static string Of(Core.Comparison.ComparisonStatus status) => status switch
    {
        Core.Comparison.ComparisonStatus.Identical => Ok,
        Core.Comparison.ComparisonStatus.Different => Info,
        Core.Comparison.ComparisonStatus.Incomplete => Warn,
        _ => Bad,
    };
}

public sealed record SummaryCard(string Title, string Value, string Detail, string Tone);

public sealed record NoticeRow(string Title, string Text, string Label, string Tone);

public sealed record TableRow(string Name, string Kind, string Rows, string Columns, string PrimaryKey, string Flags, string Indexes, string ForeignKeys, string Size, string? Error)
{
    public bool HasError => Error is not null;
}

public sealed record IndexRow(string Name, string Table, string Columns, string Kind, string Size);

public sealed record ViolationRow(string Table, string ParentTable, string ForeignKeyId, string Rows);

public sealed record DefinitionRow(string Definition, string OnUpdate, string OnDelete);

public sealed record FactRow(string Name, string Value);

public sealed record BreakdownRow(string Name, string Kind, string Pages, string Size, string Unused, double SharePercent);

public sealed record ObservationRow(
    string Title, string RuleId, string Category, string SeverityLabel, string Tone, string Explanation, IReadOnlyList<string> Evidence, string Caveat);

/// <summary>Display-ready view of an <see cref="InspectionReport"/>. All formatting happens here, not in XAML.</summary>
public sealed class ReportViewModel
{
    public ReportViewModel(InspectionReport report)
    {
        Report = report;
        FileName = report.File.FileName;
        StatusText = Format.Status(report.Status);
        StatusTone = Tone.Of(report.Status);
        Summary = report.Summary;
        Subtitle = $"{Format.Bytes(report.File.SizeBytes)} · " +
                   (report.Engine is { } e ? $"SQLite {e.Version} · " : "") +
                   $"inspected in {Format.Duration(report.ElapsedMs)} · opened read-only";

        Cards = BuildCards(report);
        Notices = report.Notices
            .Select(n => new NoticeRow(n.Title, n.Text, n.Severity == NoticeSeverity.Warning ? "Warning" : "Note", n.Severity == NoticeSeverity.Warning ? Tone.Warn : Tone.Info))
            .ToList();

        var i = report.Integrity;
        IntegrityTitle = i.Mode switch
        {
            IntegrityCheckMode.Full => $"PRAGMA integrity_check({i.MaxErrors})",
            IntegrityCheckMode.Quick => $"PRAGMA quick_check({i.MaxErrors})",
            _ => "Integrity check turned off",
        };
        IntegrityStatus = Format.Status(i.Status);
        IntegrityTone = Tone.Of(i.Status);
        IntegrityMessage = i.Message + (i.ElapsedMs > 0 ? $" ({Format.Duration(i.ElapsedMs)})" : "");
        IntegrityMessages = i.Messages;
        IntegrityExplanation = i.Mode == IntegrityCheckMode.Quick
            ? "quick_check verifies the b-tree structure of every table and index but does not compare index entries with table rows or check UNIQUE, CHECK and NOT NULL constraints. It is much faster than integrity_check."
            : "integrity_check verifies the b-tree structure of every table and index, that every index entry matches its table row, and UNIQUE, CHECK and NOT NULL constraints. It never repairs anything.";

        var s = report.Schema;
        SchemaStatus = Format.Status(s.Status);
        SchemaTone = Tone.Of(s.Status);
        SchemaMessage = s.Message;
        Tables = s.Tables.Select(t => new TableRow(
            t.Name,
            t.Kind.ToString().ToLowerInvariant(),
            t.RowCountState switch
            {
                RowCountState.Counted => Format.Number(t.RowCount ?? 0),
                RowCountState.NotRequested => "not counted",
                RowCountState.NotApplicable => "–",
                RowCountState.TimedOut => "time limit",
                RowCountState.Cancelled => "cancelled",
                _ => "failed",
            },
            t.ColumnCount?.ToString(CultureInfo.InvariantCulture) ?? "–",
            t.PrimaryKey.Count > 0 ? string.Join(", ", t.PrimaryKey) : "none",
            string.Join(", ", new[] { t.WithoutRowid ? "WITHOUT ROWID" : null, t.Strict ? "STRICT" : null, t.HasRowidAlias ? "rowid alias" : null }.OfType<string>()),
            t.IndexCount.ToString(CultureInfo.InvariantCulture),
            t.ForeignKeyCount.ToString(CultureInfo.InvariantCulture),
            t.SizeBytes is { } b ? Format.Bytes(b) : "–",
            t.Error)).ToList();
        Indexes = s.Indexes.Select(x => new IndexRow(
            x.Name,
            x.Table,
            string.Join(", ", x.Columns),
            (x.Unique ? "unique" : "non-unique") + (x.Origin switch { "pk" => ", primary key", "u" => ", UNIQUE constraint", _ => "" }) + (x.Partial ? ", partial" : ""),
            x.SizeBytes is { } b ? Format.Bytes(b) : "–")).ToList();

        var f = report.ForeignKeys;
        ForeignKeyStatus = Format.Status(f.Status);
        ForeignKeyTone = Tone.Of(f.Status);
        ForeignKeyMessage = f.Message;
        Violations = f.Violations
            .Select(v => new ViolationRow(v.Table, v.ParentTable, v.ForeignKeyId.ToString(CultureInfo.InvariantCulture), Format.Number(v.Count) + (v.Truncated ? "+" : "")))
            .ToList();
        DefinitionErrors = f.DefinitionErrors.Select(e => $"{e.Table}: {e.Message}").ToList();
        Definitions = f.Definitions.Select(d => new DefinitionRow(d.Describe(), d.OnUpdate, d.OnDelete)).ToList();

        var st = report.Storage;
        StorageStatus = Format.Status(st.Status);
        StorageTone = Tone.Of(st.Status);
        StorageMessage = st.Message;
        StorageFacts = BuildFacts(report);
        var b2 = st.Breakdown;
        BreakdownStatus = Format.Status(b2.Status);
        BreakdownTone = Tone.Of(b2.Status);
        BreakdownMessage = b2.Message + (b2.UnattributedPages is { } un ? $" {Format.Number(un)} page(s) belong to no table or index (freelist, pointer-map and lock-byte pages)." : "");
        var total = Math.Max(1, b2.Objects.Sum(o => o.Bytes));
        Breakdown = b2.Objects.Select(o => new BreakdownRow(
            o.Kind == "index" && o.Table is not null ? $"{o.Name} (on {o.Table})" : o.Name,
            o.Kind, Format.Number(o.Pages), Format.Bytes(o.Bytes), Format.Bytes(o.UnusedBytes), 100.0 * o.Bytes / total)).ToList();

        Observations = report.Observations.Select(o => new ObservationRow(
            o.Title, o.RuleId, o.Category == ObservationCategory.ForeignKey ? "Foreign key" : o.Category.ToString(), o.Severity == ObservationSeverity.Consider ? "Consider" : "Info",
            o.Severity == ObservationSeverity.Consider ? Tone.Warn : Tone.Info, o.Explanation, o.Evidence, "Caveat: " + o.Caveat)).ToList();
        ObservationsHeader = report.Observations.Count == 0
            ? "No observations."
            : $"{report.Observations.Count} observation(s). Each names its rule and evidence. They are prompts for a review by someone who knows the application's queries; nothing is changed.";
    }

    public InspectionReport Report { get; }

    public string FileName { get; }
    public string StatusText { get; }
    public string StatusTone { get; }
    public string Summary { get; }
    public string Subtitle { get; }
    public IReadOnlyList<SummaryCard> Cards { get; }
    public IReadOnlyList<NoticeRow> Notices { get; }

    public string IntegrityTitle { get; }
    public string IntegrityStatus { get; }
    public string IntegrityTone { get; }
    public string IntegrityMessage { get; }
    public string IntegrityExplanation { get; }
    public IReadOnlyList<string> IntegrityMessages { get; }
    public bool HasIntegrityMessages => IntegrityMessages.Count > 0;

    public string SchemaStatus { get; }
    public string SchemaTone { get; }
    public string SchemaMessage { get; }
    public IReadOnlyList<TableRow> Tables { get; }
    public IReadOnlyList<IndexRow> Indexes { get; }

    public string ForeignKeyStatus { get; }
    public string ForeignKeyTone { get; }
    public string ForeignKeyMessage { get; }
    public IReadOnlyList<ViolationRow> Violations { get; }
    public bool HasViolations => Violations.Count > 0;
    public IReadOnlyList<string> DefinitionErrors { get; }
    public bool HasDefinitionErrors => DefinitionErrors.Count > 0;
    public IReadOnlyList<DefinitionRow> Definitions { get; }
    public bool HasDefinitions => Definitions.Count > 0;

    public string StorageStatus { get; }
    public string StorageTone { get; }
    public string StorageMessage { get; }
    public IReadOnlyList<FactRow> StorageFacts { get; }
    public string BreakdownStatus { get; }
    public string BreakdownTone { get; }
    public string BreakdownMessage { get; }
    public IReadOnlyList<BreakdownRow> Breakdown { get; }
    public bool HasBreakdown => Breakdown.Count > 0;

    public IReadOnlyList<ObservationRow> Observations { get; }
    public string ObservationsHeader { get; }

    private static List<SummaryCard> BuildCards(InspectionReport r)
    {
        var cards = new List<SummaryCard>
        {
            new("Integrity", Format.Status(r.Integrity.Status), r.Integrity.Message, Tone.Of(r.Integrity.Status)),
            new("Foreign keys", Format.Status(r.ForeignKeys.Status), r.ForeignKeys.Message, Tone.Of(r.ForeignKeys.Status)),
            new("Schema", $"{r.Schema.Tables.Count(t => t.Kind == TableKind.Table)} tables · {r.Schema.Indexes.Count} indexes", r.Schema.Message, Tone.Of(r.Schema.Status)),
            new("Observations", r.Observations.Count.ToString(CultureInfo.InvariantCulture),
                $"{r.Observations.Count(o => o.Severity == ObservationSeverity.Consider)} worth reviewing",
                r.Observations.Any(o => o.Severity == ObservationSeverity.Consider) ? Tone.Warn : Tone.Ok),
            new("File size", Format.Bytes(r.File.SizeBytes),
                r.File.Wal.Exists ? $"-wal file: {Format.Bytes(r.File.Wal.SizeBytes)}" : "no -wal file", Tone.Neutral),
        };
        if (r.Settings is { } s)
        {
            cards.Add(new SummaryCard("Pages", $"{Format.Number(s.PageCount)} × {Format.Number(s.PageSize)} B",
                $"{Format.Number(s.FreelistCount)} free" + (r.Storage.FreelistRatio is { } ratio ? $" ({Format.Percent(ratio)})" : ""), Tone.Neutral));
            cards.Add(new SummaryCard("Journal mode", s.JournalMode, $"auto_vacuum {s.AutoVacuum} · {s.Encoding}", Tone.Neutral));
            cards.Add(new SummaryCard("Versions", $"user_version {s.UserVersion}",
                $"application_id {s.ApplicationId} · schema_version {s.SchemaVersion}", Tone.Neutral));
        }

        if (r.Status == OverallStatus.Unreadable)
        {
            cards.Insert(0, new SummaryCard("Opening", Format.Status(r.Open.Status), r.Open.Message, Tone.Bad));
        }

        return cards;
    }

    private static List<FactRow> BuildFacts(InspectionReport r)
    {
        var facts = new List<FactRow> { new("File size", $"{Format.Bytes(r.File.SizeBytes)} ({Format.Number(r.File.SizeBytes)} bytes)") };
        if (r.Settings is { } s)
        {
            facts.Add(new FactRow("Page size", $"{Format.Number(s.PageSize)} bytes"));
            facts.Add(new FactRow("Pages", Format.Number(s.PageCount)));
            facts.Add(new FactRow("Free pages", $"{Format.Number(s.FreelistCount)}" +
                                                (r.Storage.FreelistRatio is { } ratio ? $" ({Format.Percent(ratio)}, {Format.Bytes(r.Storage.FreelistBytes ?? 0)})" : "")));
            facts.Add(new FactRow("auto_vacuum", s.AutoVacuum));
            facts.Add(new FactRow("Journal mode", s.JournalMode));
        }

        foreach (var side in new[] { r.File.Wal, r.File.Shm, r.File.Journal })
        {
            facts.Add(new FactRow(side.Suffix + " file", side.Exists ? Format.Bytes(side.SizeBytes) : "none"));
        }

        if (r.Header is { } h)
        {
            facts.Add(new FactRow("Header", $"format {h.WriteVersion}/{h.ReadVersion} ({(h.IsWalMode ? "WAL" : "rollback journal")}), " +
                                            $"{h.ReservedBytesPerPage} reserved bytes per page, change counter {h.FileChangeCounter}"));
            facts.Add(new FactRow("Last written by", "SQLite " + HeaderReader.FormatVersionNumber(h.WriterSqliteVersionNumber)));
        }

        return facts;
    }
}

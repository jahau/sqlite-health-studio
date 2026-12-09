using System.Text.Json;
using SqliteHealthStudio.Core;
using SqliteHealthStudio.Reports;

namespace SqliteHealthStudio.Tests;

public class ReportTests
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static InspectionReport Findings(TempDir dir) =>
        new DatabaseInspector(new FixedTimeProvider(FixedTime)).Inspect(Fixtures.WithFindings(dir.File("findings.sqlite")),
            cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public void ReportsNeverContainRowValues()
    {
        using var dir = new TempDir();
        foreach (var report in new[]
                 {
                     Findings(dir),
                     new DatabaseInspector().Inspect(Fixtures.Healthy(dir.File("healthy.sqlite")), cancellationToken: TestContext.Current.CancellationToken),
                     new DatabaseInspector().Inspect(Fixtures.Malformed(dir.File("malformed.sqlite")), cancellationToken: TestContext.Current.CancellationToken),
                 })
        {
            foreach (var output in new[] { JsonReportWriter.Render(report), HtmlReportWriter.Render(report), TextReportWriter.Render(report) })
            {
                Assert.DoesNotContain(Fixtures.Canary, output, StringComparison.Ordinal);
                Assert.DoesNotContain("example.invalid", output, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void FullPathOnlyWhenAsked()
    {
        using var dir = new TempDir();
        var report = Findings(dir);
        var full = report.File.FullPath!;
        Assert.DoesNotContain(JsonEscaped(full), JsonReportWriter.Render(report), StringComparison.Ordinal);
        Assert.DoesNotContain(full, HtmlReportWriter.Render(report), StringComparison.Ordinal);
        Assert.DoesNotContain(full, TextReportWriter.Render(report), StringComparison.Ordinal);

        var include = new ReportOptions { IncludeFullPath = true };
        Assert.Contains(JsonEscaped(full), JsonReportWriter.Render(report, include), StringComparison.Ordinal);
        Assert.Contains(System.Net.WebUtility.HtmlEncode(full), HtmlReportWriter.Render(report, include), StringComparison.Ordinal);
    }

    [Fact]
    public void JsonHasSchemaVersionAndRequiredFields()
    {
        using var dir = new TempDir();
        using var doc = JsonDocument.Parse(JsonReportWriter.Render(Findings(dir)));
        using var schema = JsonDocument.Parse(JsonReportWriter.ReadSchema());
        var root = doc.RootElement;
        Assert.Equal(JsonReportWriter.SchemaVersion, root.GetProperty("schema_version").GetString());
        Assert.False(root.GetProperty("privacy").GetProperty("contains_row_values").GetBoolean());
        AssertRequired(schema.RootElement, root);
        var inspectionSchema = schema.RootElement.GetProperty("$defs").GetProperty("inspection");
        var inspection = root.GetProperty("inspection");
        AssertRequired(inspectionSchema, inspection);
        foreach (var (name, value) in inspectionSchema.GetProperty("properties").EnumerateObject().Select(p => (p.Name, p.Value)))
        {
            if (value.TryGetProperty("required", out _) && inspection.GetProperty(name).ValueKind == JsonValueKind.Object)
            {
                AssertRequired(value, inspection.GetProperty(name));
            }
        }

        Assert.Equal("problems", inspection.GetProperty("status").GetString());
        Assert.Equal("2026-12-01T12:00:00+00:00", inspection.GetProperty("inspected_at").GetString());
        Assert.Contains(inspection.GetProperty("observations").EnumerateArray(), o => o.GetProperty("rule_id").GetString() == IndexAnalyzer.DuplicateIndex);
        Assert.False(inspection.GetProperty("header").TryGetProperty("is_wal_mode", out _));
    }

    [Fact]
    public void DeterministicOutputIsByteIdentical()
    {
        using var dir = new TempDir();
        var path = Fixtures.WithFindings(dir.File("findings.sqlite"));
        var a = new DatabaseInspector().Inspect(path, cancellationToken: TestContext.Current.CancellationToken);
        var b = new DatabaseInspector().Inspect(path, cancellationToken: TestContext.Current.CancellationToken);
        var json = JsonReportWriter.Render(a, ReportOptions.Deterministic);
        Assert.Equal(json, JsonReportWriter.Render(b, ReportOptions.Deterministic));
        Assert.Equal(HtmlReportWriter.Render(a, ReportOptions.Deterministic), HtmlReportWriter.Render(b, ReportOptions.Deterministic));
        Assert.DoesNotContain("elapsed_ms", json, StringComparison.Ordinal);
        Assert.DoesNotContain("inspected_at", json, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', json);
        Assert.EndsWith("}\n", json, StringComparison.Ordinal);
    }

    [Fact]
    public void HtmlIsSelfContainedAndEscaped()
    {
        using var dir = new TempDir();
        var path = Fixtures.Create(dir.File("x.sqlite"), """
            CREATE TABLE "<script>alert('t')</script>" (id INTEGER PRIMARY KEY, "<img src=x onerror=alert(1)>" TEXT);
            CREATE INDEX "<i>ix</i>" ON "<script>alert('t')</script>"("<img src=x onerror=alert(1)>");
            CREATE INDEX "<i>ix2</i>" ON "<script>alert('t')</script>"("<img src=x onerror=alert(1)>");
            """);
        var report = new DatabaseInspector().Inspect(path, cancellationToken: TestContext.Current.CancellationToken);
        var html = HtmlReportWriter.Render(report);

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<i>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", html, StringComparison.Ordinal);
        Assert.DoesNotContain(" src=", html.Replace("src=x", "", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("Content-Security-Policy", html, StringComparison.Ordinal);
        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TextEscapesControlCharacters()
    {
        using var dir = new TempDir();
        var path = Fixtures.Create(dir.File("x.sqlite"), "CREATE TABLE \"evil\u001b[31m‮name\" (a); CREATE INDEX i1 ON \"evil\u001b[31m‮name\"(a); CREATE INDEX i2 ON \"evil\u001b[31m‮name\"(a);");
        var report = new DatabaseInspector().Inspect(path, cancellationToken: TestContext.Current.CancellationToken);
        var text = TextReportWriter.Render(report);
        Assert.DoesNotContain('\u001b', text);
        Assert.DoesNotContain('‮', text);
        Assert.Contains("\\u001b", text, StringComparison.Ordinal);
    }

    [Fact]
    public void UnreadableReportsRender()
    {
        using var dir = new TempDir();
        var report = new DatabaseInspector().Inspect(dir.File("missing.sqlite"), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("unreadable", JsonReportWriter.Render(report), StringComparison.Ordinal);
        Assert.Contains("Could not be inspected", HtmlReportWriter.Render(report), StringComparison.Ordinal);
        Assert.Contains("does not exist", TextReportWriter.Render(report), StringComparison.Ordinal);
    }

    private static void AssertRequired(JsonElement schema, JsonElement value)
    {
        foreach (var name in schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!))
        {
            Assert.True(value.TryGetProperty(name, out _), $"missing required property {name}");
        }
    }

    private static string JsonEscaped(string text) => JsonSerializer.Serialize(text)[1..^1];

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

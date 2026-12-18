using System.Text.Json;
using SqliteHealthStudio.Core.Comparison;
using SqliteHealthStudio.Reports;

namespace SqliteHealthStudio.Tests;

public class SchemaComparisonReportTests
{
    private static readonly DateTimeOffset FixedTime = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static SchemaComparison CompareFindings(TempDir dir) =>
        new SchemaComparer(new FixedTimeProvider(FixedTime)).Compare(
            Fixtures.Healthy(dir.File("healthy.sqlite")), Fixtures.WithFindings(dir.File("findings.sqlite")),
            cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public void JsonHasKindVersionAndRequiredFields()
    {
        using var dir = new TempDir();
        using var doc = JsonDocument.Parse(SchemaComparisonJsonWriter.Render(CompareFindings(dir)));
        using var schema = JsonDocument.Parse(SchemaComparisonJsonWriter.ReadSchema());
        var root = doc.RootElement;
        var defs = schema.RootElement.GetProperty("$defs");
        Assert.Equal(SchemaComparisonJsonWriter.SchemaVersion, root.GetProperty("schema_version").GetString());
        Assert.Equal("schema_comparison", root.GetProperty("kind").GetString());
        Assert.False(root.GetProperty("privacy").GetProperty("contains_row_values").GetBoolean());
        AssertRequired(schema.RootElement, root);
        var comparison = root.GetProperty("comparison");
        AssertRequired(defs.GetProperty("comparison"), comparison);
        AssertRequired(defs.GetProperty("database"), comparison.GetProperty("left"));
        AssertRequired(defs.GetProperty("database"), comparison.GetProperty("right"));
        var allowedProperties = defs.GetProperty("difference").GetProperty("properties").GetProperty("property").GetProperty("enum")
            .EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? null : e.GetString()).ToList();
        var differences = comparison.GetProperty("differences").EnumerateArray().ToList();
        Assert.NotEmpty(differences);
        foreach (var d in differences)
        {
            AssertRequired(defs.GetProperty("difference"), d);
            Assert.Contains(d.GetProperty("property").ValueKind == JsonValueKind.Null ? null : d.GetProperty("property").GetString(), allowedProperties);
        }

        Assert.Equal("different", comparison.GetProperty("status").GetString());
        Assert.Equal("2026-12-01T12:00:00+00:00", comparison.GetProperty("compared_at").GetString());
        Assert.Contains(differences, d => d.GetProperty("object_type").GetString() == "foreign_key" || d.GetProperty("object_type").GetString() == "table");
        Assert.False(comparison.GetProperty("counts").TryGetProperty("total", out _));
        Assert.Equal([null, .. SchemaProperties.Order], allowedProperties);
    }

    [Fact]
    public void DeterministicOutputIsByteIdentical()
    {
        using var dir = new TempDir();
        var left = Fixtures.WithFindings(dir.File("left.sqlite"));
        var right = Fixtures.Create(dir.File("right.sqlite"), """
            CREATE TABLE authors (id INTEGER PRIMARY KEY, name TEXT NOT NULL, born INTEGER);
            CREATE TABLE "Books" (id INTEGER PRIMARY KEY, author_id INTEGER REFERENCES authors(id) ON DELETE CASCADE, title TEXT NOT NULL);
            CREATE INDEX books_title ON "Books"(title) WHERE title IS NOT NULL;
            CREATE VIEW recent AS SELECT * FROM "Books";
            """);
        var a = new SchemaComparer().Compare(left, right, cancellationToken: TestContext.Current.CancellationToken);
        var b = new SchemaComparer().Compare(left, right, cancellationToken: TestContext.Current.CancellationToken);

        var json = SchemaComparisonJsonWriter.Render(a, ReportOptions.Deterministic);
        Assert.Equal(json, SchemaComparisonJsonWriter.Render(b, ReportOptions.Deterministic));
        Assert.Equal(SchemaComparisonTextWriter.Render(a, ReportOptions.Deterministic), SchemaComparisonTextWriter.Render(b, ReportOptions.Deterministic));
        Assert.DoesNotContain("elapsed_ms", json, StringComparison.Ordinal);
        Assert.DoesNotContain("compared_at", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"full_path\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', json);
        Assert.EndsWith("}\n", json, StringComparison.Ordinal);
    }

    [Fact]
    public void OutputsNeverContainRowValuesOrTheFullPathByDefault()
    {
        using var dir = new TempDir();
        var c = CompareFindings(dir);
        foreach (var output in new[] { SchemaComparisonJsonWriter.Render(c), SchemaComparisonTextWriter.Render(c) })
        {
            Assert.DoesNotContain(Fixtures.Canary, output, StringComparison.Ordinal);
            Assert.DoesNotContain("example.invalid", output, StringComparison.Ordinal);
            Assert.DoesNotContain(dir.Root, output, StringComparison.Ordinal);
            Assert.DoesNotContain(JsonSerializer.Serialize(dir.Root)[1..^1], output, StringComparison.Ordinal);
        }

        var include = new ReportOptions { IncludeFullPath = true };
        Assert.Contains(JsonSerializer.Serialize(c.Left.FullPath)[1..^1], SchemaComparisonJsonWriter.Render(c, include), StringComparison.Ordinal);
        Assert.Contains(c.Right.FullPath!, SchemaComparisonTextWriter.Render(c, include), StringComparison.Ordinal);
    }

    [Fact]
    public void TextGroupsDifferencesAndEscapesControlCharacters()
    {
        using var dir = new TempDir();
        var c = new SchemaComparer().Compare(
            Fixtures.Create(dir.File("a.sqlite"), "CREATE TABLE t (a); CREATE VIEW v AS SELECT 1;"),
            Fixtures.Create(dir.File("b.sqlite"), "CREATE TABLE t (a, \"evil\u001b[31m‮name\" TEXT); CREATE VIEW v AS SELECT 2;"),
            cancellationToken: TestContext.Current.CancellationToken);
        var text = SchemaComparisonTextWriter.Render(c);

        Assert.DoesNotContain('\u001b', text);
        Assert.DoesNotContain('‮', text);
        Assert.Contains("\\u001b", text, StringComparison.Ordinal);
        Assert.Contains("\nColumns\n  + Column t.", text, StringComparison.Ordinal);
        Assert.Contains("\nViews\n  ~ View v: definition changed.\n      - CREATE VIEW v AS SELECT 1\n      + CREATE VIEW v AS SELECT 2\n", text, StringComparison.Ordinal);
        Assert.Contains("Status: Differences found", text, StringComparison.Ordinal);
    }

    [Fact]
    public void UnreadableComparisonsRender()
    {
        using var dir = new TempDir();
        var c = new SchemaComparer().Compare(dir.File("missing.sqlite"), Fixtures.Healthy(dir.File("h.sqlite")),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Contains("\"status\": \"unreadable\"", SchemaComparisonJsonWriter.Render(c), StringComparison.Ordinal);
        Assert.Contains("does not exist", SchemaComparisonTextWriter.Render(c), StringComparison.Ordinal);
    }

    [Fact]
    public void InspectionReportIsUnchangedByTheComparisonFeature()
    {
        // The committed example report is regenerated by CI; here we only check that the inspection JSON has no comparison fields.
        using var dir = new TempDir();
        var report = new Core.DatabaseInspector().Inspect(Fixtures.Healthy(dir.File("h.sqlite")), cancellationToken: TestContext.Current.CancellationToken);
        var json = JsonReportWriter.Render(report, ReportOptions.Deterministic);
        Assert.DoesNotContain("compared_at", json, StringComparison.Ordinal);
        Assert.DoesNotContain("schema_comparison", json, StringComparison.Ordinal);
        Assert.StartsWith("{\n  \"schema_version\": \"1.0\",\n  \"generator\"", json, StringComparison.Ordinal);
    }

    private static void AssertRequired(JsonElement schema, JsonElement value)
    {
        foreach (var name in schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()!))
        {
            Assert.True(value.TryGetProperty(name, out _), $"missing required property {name}");
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

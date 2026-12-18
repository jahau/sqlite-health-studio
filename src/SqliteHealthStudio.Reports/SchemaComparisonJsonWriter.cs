using System.Text.Json;
using SqliteHealthStudio.Core.Comparison;

namespace SqliteHealthStudio.Reports;

/// <summary>
/// Writes a schema comparison as versioned JSON (<c>schemas/schema-comparison-v1.schema.json</c>). Same conventions as the
/// inspection report: snake_case names, enums as strings, fixed property order, sorted arrays, LF newlines. Its
/// <c>schema_version</c> is independent of the inspection report's.
/// </summary>
public static class SchemaComparisonJsonWriter
{
    public const string SchemaVersion = "1.0";

    /// <summary>The value of the top-level <c>kind</c> property, which tells a comparison from an inspection report.</summary>
    public const string Kind = "schema_comparison";

    public static string Render(SchemaComparison comparison, ReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        options ??= ReportOptions.Default;
        var root = new Root(
            SchemaVersion,
            Kind,
            new GeneratorInfo("sqlite-health-studio", comparison.ToolVersion),
            new PrivacyInfo(ContainsRowValues: false, ContainsFullPath: options.IncludeFullPath),
            comparison);
        return JsonSerializer.Serialize(root, JsonReportWriter.CreateOptions(options)) + "\n";
    }

    /// <summary>The published JSON Schema for <see cref="SchemaVersion"/>.</summary>
    public static string ReadSchema()
    {
        using var stream = typeof(SchemaComparisonJsonWriter).Assembly.GetManifestResourceStream("schema-comparison-v1.schema.json")
                           ?? throw new InvalidOperationException("Embedded schema not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private sealed record Root(string SchemaVersion, string Kind, GeneratorInfo Generator, PrivacyInfo Privacy, SchemaComparison Comparison);

    private sealed record GeneratorInfo(string Name, string Version);

    private sealed record PrivacyInfo(bool ContainsRowValues, bool ContainsFullPath);
}

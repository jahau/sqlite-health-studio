using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using SqliteHealthStudio.Core;

namespace SqliteHealthStudio.Reports;

/// <summary>
/// Writes the versioned JSON report (<c>schemas/report-v1.schema.json</c>): snake_case names, enums as strings,
/// properties in a fixed order, arrays sorted by the inspector, LF newlines.
/// </summary>
public static class JsonReportWriter
{
    public const string SchemaVersion = "1.0";

    public static string Render(InspectionReport report, ReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        options ??= ReportOptions.Default;
        var root = new JsonReportRoot(
            SchemaVersion,
            new GeneratorInfo("sqlite-health-studio", report.ToolVersion),
            new PrivacyInfo(ContainsRowValues: false, ContainsFullPath: options.IncludeFullPath),
            report);
        return JsonSerializer.Serialize(root, CreateOptions(options)) + "\n";
    }

    /// <summary>The published JSON Schema for <see cref="SchemaVersion"/>.</summary>
    public static string ReadSchema()
    {
        using var stream = typeof(JsonReportWriter).Assembly.GetManifestResourceStream("report-v1.schema.json")
                           ?? throw new InvalidOperationException("Embedded schema not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Serializer settings shared with <see cref="SchemaComparisonJsonWriter"/>.</summary>
    internal static JsonSerializerOptions CreateOptions(ReportOptions options)
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Kind != JsonTypeInfoKind.Object)
            {
                return;
            }

            for (var i = info.Properties.Count - 1; i >= 0; i--)
            {
                var property = info.Properties[i];
                var omit =
                    property.Set is null // computed convenience properties such as is_wal_mode
                    || (!options.IncludeTimings && property.Name == "elapsed_ms")
                    || (!options.IncludeTimestamp && property.Name is "inspected_at" or "compared_at")
                    || (!options.IncludeFullPath && property.Name == "full_path");
                if (omit)
                {
                    info.Properties.RemoveAt(i);
                }
            }
        });

        return new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            WriteIndented = true,
            NewLine = "\n",
            TypeInfoResolver = resolver,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
        };
    }

    private sealed record JsonReportRoot(string SchemaVersion, GeneratorInfo Generator, PrivacyInfo Privacy, InspectionReport Inspection);

    private sealed record GeneratorInfo(string Name, string Version);

    private sealed record PrivacyInfo(bool ContainsRowValues, bool ContainsFullPath);
}

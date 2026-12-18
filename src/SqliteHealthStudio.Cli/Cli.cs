using System.Globalization;
using SqliteHealthStudio.Core;
using SqliteHealthStudio.Core.Comparison;
using SqliteHealthStudio.Reports;

namespace SqliteHealthStudio.Cli;

/// <summary>Argument parsing and exit codes for the <c>sqlite-health</c> command.</summary>
internal static class Cli
{
    public const int ExitOk = 0;
    public const int ExitProblems = 1;
    public const int ExitUsage = 2;
    public const int ExitUnreadable = 3;

    public const string Usage = """
        Usage: sqlite-health [inspect] DATABASE [options]
               sqlite-health compare-schema LEFT RIGHT [compare options]
               sqlite-health schema [report | comparison] | --help | --version

        Inspects a SQLite database read-only and prints a summary. Never modifies the database.

        Options:
          --html FILE              Also write a self-contained HTML report
          --json FILE              Also write a JSON report (schemas/report-v1.schema.json)
          --quick                  Run quick_check instead of integrity_check
          --no-integrity           Skip the integrity check
          --max-errors N           Stop the integrity check after N messages (default 100)
          --time-limit SECONDS     Time limit for each expensive check (default: 120 integrity, 60 others)
          --no-row-counts          Do not count rows
          --no-size-breakdown      Do not measure per-table sizes with dbstat
          --busy-timeout SECONDS   Wait this long for another process's lock (default 2)
          --no-snapshot            Do not hold one read transaction for the whole inspection
          --immutable              Open with immutable=1 (read-only media; ignores -wal content)
          --include-full-path      Put the absolute path into reports (default: file name only)
          --deterministic          Leave timestamps and timings out of reports

        Exit codes: 0 no problems, 1 problems found, 2 usage error, 3 could not inspect.

        compare-schema compares the schemas of two databases read-only (LEFT = before, RIGHT = after) and
        lists added, removed and changed tables, columns, indexes, foreign keys, views and triggers. It never
        modifies either database, reads no rows and generates no migration.

        Compare options:
          --format text|json       Output format (default text; JSON: schemas/schema-comparison-v1.schema.json)
          --output FILE            Write the output to FILE instead of standard output
          --time-limit SECONDS     Time limit for reading each schema (default 60)
          --busy-timeout SECONDS   Wait this long for another process's lock (default 2)
          --immutable              Open both with immutable=1 (read-only media; ignores -wal content)
          --include-full-path      Put absolute paths into the output (default: file names only)
          --deterministic          Leave the timestamp and timings out of the output

        Exit codes: 0 identical, 1 differences found, 2 usage error, 3 could not read a schema.
        """;

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            stdout.Write(Usage);
            return args.Length == 0 ? ExitUsage : ExitOk;
        }

        if (args[0] is "--version" or "version")
        {
            stdout.WriteLine("sqlite-health " + DatabaseInspector.ToolVersion);
            return ExitOk;
        }

        if (args[0] == "schema")
        {
            switch (args.Length == 1 ? "report" : args[1])
            {
                case "report" when args.Length <= 2:
                    stdout.Write(JsonReportWriter.ReadSchema());
                    return ExitOk;
                case "comparison" when args.Length == 2:
                    stdout.Write(SchemaComparisonJsonWriter.ReadSchema());
                    return ExitOk;
                default:
                    stderr.WriteLine("sqlite-health: schema takes 'report' or 'comparison'.");
                    stderr.WriteLine("Run 'sqlite-health --help' for usage.");
                    return ExitUsage;
            }
        }

        if (args[0] == "compare-schema")
        {
            return CompareSchema(args[1..], stdout, stderr, cancellationToken);
        }

        var rest = args[0] == "inspect" ? args[1..] : args;
        string? database = null, html = null, json = null;
        var options = new InspectionOptions();
        var reportOptions = new ReportOptions();
        try
        {
            for (var i = 0; i < rest.Length; i++)
            {
                var a = rest[i];
                string Next() => i + 1 < rest.Length ? rest[++i] : throw new UsageException($"{a} needs a value.");
                switch (a)
                {
                    case "--html": html = Next(); break;
                    case "--json": json = Next(); break;
                    case "--quick": options = options with { IntegrityCheck = IntegrityCheckMode.Quick }; break;
                    case "--no-integrity": options = options with { IntegrityCheck = IntegrityCheckMode.Skip }; break;
                    case "--max-errors": options = options with { MaxIntegrityErrors = Int(Next(), a) }; break;
                    case "--time-limit":
                        var limit = TimeSpan.FromSeconds(Int(Next(), a));
                        options = options with
                        {
                            IntegrityTimeLimit = limit,
                            RowCountTimeLimit = limit,
                            ForeignKeyTimeLimit = limit,
                            SizeBreakdownTimeLimit = limit,
                        };
                        break;
                    case "--no-row-counts": options = options with { CountRows = false }; break;
                    case "--no-size-breakdown": options = options with { SizeBreakdown = false }; break;
                    case "--busy-timeout": options = options with { BusyTimeout = TimeSpan.FromSeconds(Int(Next(), a)) }; break;
                    case "--no-snapshot": options = options with { ConsistentSnapshot = false }; break;
                    case "--immutable": options = options with { Immutable = true }; break;
                    case "--include-full-path": reportOptions = reportOptions with { IncludeFullPath = true }; break;
                    case "--deterministic": reportOptions = reportOptions with { IncludeTimestamp = false, IncludeTimings = false }; break;
                    default:
                        if (a.StartsWith('-') || database is not null)
                        {
                            throw new UsageException($"Unexpected argument: {a}");
                        }

                        database = a;
                        break;
                }
            }

            if (database is null)
            {
                throw new UsageException("Missing DATABASE.");
            }

            options.Validate();
        }
        catch (Exception ex) when (ex is UsageException or ArgumentOutOfRangeException)
        {
            stderr.WriteLine("sqlite-health: " + ex.Message);
            stderr.WriteLine("Run 'sqlite-health --help' for usage.");
            return ExitUsage;
        }

        foreach (var output in new[] { html, json })
        {
            if (output is not null && ReportFiles.IsDatabaseOrSideFile(output, database))
            {
                stderr.WriteLine("sqlite-health: refusing to write a report over the database or its side files.");
                return ExitUsage;
            }
        }

        var report = new DatabaseInspector().Inspect(database, options, cancellationToken: cancellationToken);
        stdout.Write(TextReportWriter.Render(report, reportOptions));
        try
        {
            if (html is not null)
            {
                ReportFiles.Write(html, HtmlReportWriter.Render(report, reportOptions), database);
            }

            if (json is not null)
            {
                ReportFiles.Write(json, JsonReportWriter.Render(report, reportOptions), database);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.WriteLine("sqlite-health: could not write the report: " + ex.Message);
            return ExitUnreadable;
        }

        return report.Status switch
        {
            OverallStatus.Unreadable => ExitUnreadable,
            OverallStatus.Problems => ExitProblems,
            _ => ExitOk,
        };
    }

    private static int CompareSchema(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken)
    {
        var databases = new List<string>();
        string? output = null;
        var format = "text";
        var options = new SchemaComparisonOptions();
        var reportOptions = new ReportOptions();
        try
        {
            for (var i = 0; i < args.Length; i++)
            {
                var a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new UsageException($"{a} needs a value.");
                switch (a)
                {
                    case "--format":
                        format = Next();
                        if (format is not ("text" or "json"))
                        {
                            throw new UsageException("--format must be text or json.");
                        }

                        break;
                    case "--output": output = Next(); break;
                    case "--time-limit": options = options with { TimeLimit = TimeSpan.FromSeconds(Int(Next(), a)) }; break;
                    case "--busy-timeout": options = options with { BusyTimeout = TimeSpan.FromSeconds(Int(Next(), a)) }; break;
                    case "--immutable": options = options with { Immutable = true }; break;
                    case "--include-full-path": reportOptions = reportOptions with { IncludeFullPath = true }; break;
                    case "--deterministic": reportOptions = reportOptions with { IncludeTimestamp = false, IncludeTimings = false }; break;
                    default:
                        if (a.StartsWith('-') || databases.Count == 2)
                        {
                            throw new UsageException($"Unexpected argument: {a}");
                        }

                        databases.Add(a);
                        break;
                }
            }

            if (databases.Count < 2)
            {
                throw new UsageException("compare-schema needs two databases: LEFT and RIGHT.");
            }

            options.Validate();
        }
        catch (Exception ex) when (ex is UsageException or ArgumentOutOfRangeException)
        {
            stderr.WriteLine("sqlite-health: " + ex.Message);
            stderr.WriteLine("Run 'sqlite-health --help' for usage.");
            return ExitUsage;
        }

        if (output is not null && databases.Any(database => ReportFiles.IsDatabaseOrSideFile(output, database)))
        {
            stderr.WriteLine("sqlite-health: refusing to write over a compared database or its side files.");
            return ExitUsage;
        }

        var comparison = new SchemaComparer().Compare(databases[0], databases[1], options, cancellationToken);
        var content = format == "json"
            ? SchemaComparisonJsonWriter.Render(comparison, reportOptions)
            : SchemaComparisonTextWriter.Render(comparison, reportOptions);
        if (output is null)
        {
            stdout.Write(content);
        }
        else
        {
            try
            {
                ReportFiles.Write(output, content, databases);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                stderr.WriteLine("sqlite-health: could not write the comparison: " + ex.Message);
                return ExitUnreadable;
            }

            stdout.WriteLine($"{Format.Status(comparison.Status)}. {comparison.Summary}");
        }

        return comparison.Status switch
        {
            ComparisonStatus.Identical => ExitOk,
            ComparisonStatus.Different => ExitProblems,
            _ => ExitUnreadable,
        };
    }

    private static int Int(string value, string option) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new UsageException($"{option} needs a whole number.");

    private sealed class UsageException(string message) : Exception(message);
}

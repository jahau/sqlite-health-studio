namespace SqliteHealthStudio.Reports;

/// <summary>
/// What goes into an exported report. Reports never contain row values: the inspector does not read any. The defaults
/// also leave out the absolute path, which often contains a user name.
/// </summary>
public sealed record ReportOptions
{
    public static ReportOptions Default { get; } = new();

    /// <summary>Settings that make two reports of the same file byte-identical: no timestamp, no timings.</summary>
    public static ReportOptions Deterministic { get; } = new() { IncludeTimestamp = false, IncludeTimings = false };

    /// <summary>Include the absolute path of the database. Off by default; the file name is always included.</summary>
    public bool IncludeFullPath { get; init; }

    /// <summary>Include when the inspection ran.</summary>
    public bool IncludeTimestamp { get; init; } = true;

    /// <summary>Include how long each check took.</summary>
    public bool IncludeTimings { get; init; } = true;
}

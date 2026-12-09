using System.Reflection;

namespace SqliteHealthStudio.Core;

/// <summary>
/// Inspects a SQLite database without modifying it. Thread-safe; each call opens its own read-only connection.
/// </summary>
public sealed class DatabaseInspector
{
    private readonly TimeProvider _timeProvider;

    public DatabaseInspector(TimeProvider? timeProvider = null) => _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>The version written into reports.</summary>
    public static string ToolVersion { get; } =
        typeof(DatabaseInspector).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>
    /// Runs the inspection on a thread-pool thread. Never throws for database problems: they are reported in the result.
    /// Cancellation interrupts the running SQLite statement and returns a partial report with <see cref="InspectionReport.Cancelled"/> set.
    /// </summary>
    public Task<InspectionReport> InspectAsync(
        string path, InspectionOptions? options = null, IProgress<InspectionProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        options ??= InspectionOptions.Default;
        options.Validate();
        return Task.Run(() => new InspectionRun(path, options, progress, cancellationToken, _timeProvider).Run(), CancellationToken.None);
    }

    /// <summary>Synchronous variant of <see cref="InspectAsync"/>.</summary>
    public InspectionReport Inspect(
        string path, InspectionOptions? options = null, IProgress<InspectionProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        options ??= InspectionOptions.Default;
        options.Validate();
        return new InspectionRun(path, options, progress, cancellationToken, _timeProvider).Run();
    }
}

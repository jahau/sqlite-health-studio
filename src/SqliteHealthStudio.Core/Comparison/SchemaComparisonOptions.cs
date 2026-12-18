namespace SqliteHealthStudio.Core.Comparison;

/// <summary>How each of the two databases is opened and how long reading its schema may take.</summary>
public sealed record SchemaComparisonOptions
{
    public static SchemaComparisonOptions Default { get; } = new();

    /// <summary>Time budget for reading the schema of one database.</summary>
    public TimeSpan TimeLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Upper bound on schema objects (tables, indexes, views, triggers) read from each sqlite_schema.</summary>
    public int MaxSchemaObjects { get; init; } = 100_000;

    /// <summary>How long to wait for another connection's lock before reporting a database as locked.</summary>
    public TimeSpan BusyTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Open both files with <c>immutable=1</c>: no locks, -wal content ignored. See <see cref="InspectionOptions.Immutable"/>.</summary>
    public bool Immutable { get; init; }

    public void Validate()
    {
        if (!(TimeLimit > TimeSpan.Zero && TimeLimit <= TimeSpan.FromHours(24)))
        {
            throw new ArgumentOutOfRangeException(nameof(TimeLimit), $"{nameof(TimeLimit)} must be between 0 and 24 hours.");
        }

        if (MaxSchemaObjects is < 1 or > 10_000_000)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxSchemaObjects), $"{nameof(MaxSchemaObjects)} must be 1–10000000.");
        }

        if (BusyTimeout < TimeSpan.Zero || BusyTimeout > TimeSpan.FromMinutes(10))
        {
            throw new ArgumentOutOfRangeException(nameof(BusyTimeout), $"{nameof(BusyTimeout)} must be 0–10 minutes.");
        }
    }

    /// <summary>The session settings shared with the inspector: same read-only open, busy timeout and immutable flag.</summary>
    internal InspectionOptions ToSessionOptions() => new()
    {
        BusyTimeout = BusyTimeout,
        Immutable = Immutable,
        MaxSchemaObjects = MaxSchemaObjects,
    };

    internal ComparisonLimits ToLimits() => new()
    {
        TimeLimitSeconds = TimeLimit.TotalSeconds,
        MaxSchemaObjects = MaxSchemaObjects,
        BusyTimeoutSeconds = BusyTimeout.TotalSeconds,
        Immutable = Immutable,
    };
}

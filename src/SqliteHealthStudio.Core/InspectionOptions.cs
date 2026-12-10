namespace SqliteHealthStudio.Core;

/// <summary>What to check and how much time and output each expensive step may use.</summary>
public sealed record InspectionOptions
{
    public static InspectionOptions Default { get; } = new();

    /// <summary>Full <c>integrity_check</c>, faster <c>quick_check</c>, or none.</summary>
    public IntegrityCheckMode IntegrityCheck { get; init; } = IntegrityCheckMode.Full;

    /// <summary>Stop the integrity check after this many error messages (the N in <c>integrity_check(N)</c>). 1–10000.</summary>
    public int MaxIntegrityErrors { get; init; } = 100;

    /// <summary>Interrupt the integrity check after this long.</summary>
    public TimeSpan IntegrityTimeLimit { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Run <c>SELECT COUNT(*)</c> on each ordinary table. Counts are numbers, never values.</summary>
    public bool CountRows { get; init; } = true;

    /// <summary>Total time budget for all row counts.</summary>
    public TimeSpan RowCountTimeLimit { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Stop reading <c>foreign_key_check</c> rows for one table after this many. 1–1000000.</summary>
    public int MaxForeignKeyViolationsPerTable { get; init; } = 10_000;

    /// <summary>Total time budget for the foreign key check.</summary>
    public TimeSpan ForeignKeyTimeLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Compute per-table and per-index sizes with the <c>dbstat</c> virtual table, when SQLite has it.</summary>
    public bool SizeBreakdown { get; init; } = true;

    /// <summary>Interrupt the size breakdown after this long.</summary>
    public TimeSpan SizeBreakdownTimeLimit { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>How long to wait for another connection's lock before reporting the database as locked.</summary>
    public TimeSpan BusyTimeout { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Read every check from one read transaction so all results describe the same snapshot. In rollback-journal mode
    /// this blocks writers until the inspection ends; in WAL mode it keeps checkpoints from passing the snapshot.
    /// </summary>
    public bool ConsistentSnapshot { get; init; } = true;

    /// <summary>
    /// Open with SQLite's <c>immutable=1</c> URI parameter: no locks and no -wal/-shm access. Only correct for files that
    /// nothing else can change (read-only media, a copied file). Content still in a -wal file is ignored.
    /// </summary>
    public bool Immutable { get; init; }

    /// <summary>Upper bound on schema objects (tables, indexes, views, triggers) read from sqlite_schema.</summary>
    public int MaxSchemaObjects { get; init; } = 100_000;

    public void Validate()
    {
        Require(MaxIntegrityErrors is >= 1 and <= 10_000, nameof(MaxIntegrityErrors), "must be 1–10000");
        Require(MaxForeignKeyViolationsPerTable is >= 1 and <= 1_000_000, nameof(MaxForeignKeyViolationsPerTable), "must be 1–1000000");
        Require(MaxSchemaObjects is >= 1 and <= 10_000_000, nameof(MaxSchemaObjects), "must be 1–10000000");
        foreach (var (value, name) in new[]
                 {
                     (IntegrityTimeLimit, nameof(IntegrityTimeLimit)), (RowCountTimeLimit, nameof(RowCountTimeLimit)),
                     (ForeignKeyTimeLimit, nameof(ForeignKeyTimeLimit)), (SizeBreakdownTimeLimit, nameof(SizeBreakdownTimeLimit)),
                 })
        {
            Require(value > TimeSpan.Zero && value <= TimeSpan.FromHours(24), name, "must be between 0 and 24 hours");
        }

        Require(BusyTimeout >= TimeSpan.Zero && BusyTimeout <= TimeSpan.FromMinutes(10), nameof(BusyTimeout), "must be 0–10 minutes");
    }

    internal InspectionLimits ToLimits() => new()
    {
        IntegrityCheck = IntegrityCheck,
        MaxIntegrityErrors = MaxIntegrityErrors,
        IntegrityTimeLimitSeconds = IntegrityTimeLimit.TotalSeconds,
        CountRows = CountRows,
        RowCountTimeLimitSeconds = RowCountTimeLimit.TotalSeconds,
        MaxForeignKeyViolationsPerTable = MaxForeignKeyViolationsPerTable,
        ForeignKeyTimeLimitSeconds = ForeignKeyTimeLimit.TotalSeconds,
        SizeBreakdown = SizeBreakdown,
        SizeBreakdownTimeLimitSeconds = SizeBreakdownTimeLimit.TotalSeconds,
        BusyTimeoutSeconds = BusyTimeout.TotalSeconds,
        ConsistentSnapshot = ConsistentSnapshot,
        Immutable = Immutable,
    };

    private static void Require(bool condition, string name, string message)
    {
        if (!condition)
        {
            throw new ArgumentOutOfRangeException(name, $"{name} {message}.");
        }
    }
}

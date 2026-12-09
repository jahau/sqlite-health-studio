using System.Diagnostics;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace SqliteHealthStudio.Core.Sql;

/// <summary>Rows returned by <see cref="ReadOnlySession.Query"/>.</summary>
internal sealed record QueryResult(IReadOnlyList<object?[]> Rows, bool Truncated);

/// <summary>A statement ran past its time limit and was interrupted.</summary>
internal sealed class TimeLimitExceededException(TimeSpan limit)
    : Exception($"Stopped after the time limit of {limit.TotalSeconds:0.###} s.")
{
    public TimeSpan Limit { get; } = limit;
}

/// <summary>A statement was refused because it is not on the allowlist.</summary>
internal sealed class StatementNotAllowedException(string sql)
    : InvalidOperationException("Refused to run a statement that is not on the read-only allowlist: " + sql);

/// <summary>
/// A connection that can only read. Defence in depth, in order:
/// <list type="number">
/// <item>opened with <c>SQLITE_OPEN_READONLY</c> through a <c>file:...?mode=ro</c> URI, without pooling;</item>
/// <item>extension loading off (API and <c>SQLITE_DBCONFIG_ENABLE_LOAD_EXTENSION</c>);</item>
/// <item>no checkpoint on close, defensive mode, untrusted schema, triggers and views off;</item>
/// <item><c>PRAGMA query_only=ON</c>;</item>
/// <item>an authorizer that denies every action except reads, allowlisted PRAGMAs and transaction control;</item>
/// <item>every statement must match <see cref="Statements.IsAllowed"/> before it is prepared.</item>
/// </list>
/// </summary>
internal sealed class ReadOnlySession : IDisposable
{
    // sqlite3_db_config verbs (sqlite3.h).
    private const int DbConfigEnableTrigger = 1003;
    private const int DbConfigEnableLoadExtension = 1005;
    private const int DbConfigNoCheckpointOnClose = 1006;
    private const int DbConfigDefensive = 1010;
    private const int DbConfigEnableView = 1015;
    private const int DbConfigTrustedSchema = 1017;

    // Authorizer action codes and results (sqlite3.h).
    private const int AuthOk = 0;
    private const int AuthDeny = 1;
    private const int ActionPragma = 19;
    private const int ActionRead = 20;
    private const int ActionSelect = 21;
    private const int ActionTransaction = 22;
    private const int ActionFunction = 31;

    private static readonly HashSet<string> PragmasWithoutArgument = new(StringComparer.OrdinalIgnoreCase)
    {
        "page_size", "page_count", "freelist_count", "journal_mode", "auto_vacuum", "encoding", "user_version",
        "application_id", "schema_version", "compile_options", "query_only", "table_list",
    };

    private static readonly HashSet<string> PragmasWithNameArgument = new(StringComparer.OrdinalIgnoreCase)
    {
        "foreign_key_check", "table_xinfo", "index_list", "index_xinfo", "foreign_key_list",
    };

    private static readonly HashSet<string> DeniedFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "load_extension", "fts3_tokenizer", "readfile", "writefile", "edit",
    };

    // How many virtual machine steps SQLite runs between calls to the progress handler.
    private const int ProgressInstructions = 1000;

    private readonly SqliteConnection _connection;
    private readonly strdelegate_authorizer _authorizer;
    private readonly int _commandTimeoutSeconds;

    private ReadOnlySession(SqliteConnection connection, int commandTimeoutSeconds)
    {
        _connection = connection;
        _commandTimeoutSeconds = commandTimeoutSeconds;
        _authorizer = Authorize;
    }

    /// <summary>Number of statements the authorizer denied; should stay 0.</summary>
    public int DeniedActions { get; private set; }

    public static ReadOnlySession Open(string path, InspectionOptions options)
    {
        // Microsoft.Data.Sqlite treats CommandTimeout 0 as "wait forever", so wait at least one second.
        var timeoutSeconds = Math.Max(1, (int)Math.Ceiling(options.BusyTimeout.TotalSeconds));
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = SqliteUri.ForReadOnly(path, options.Immutable),
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = timeoutSeconds,
        };
        var connection = new SqliteConnection(builder.ToString());
        var session = new ReadOnlySession(connection, timeoutSeconds);
        try
        {
            connection.Open();
            session.Harden();
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private void Harden()
    {
        _connection.EnableExtensions(false);
        var db = _connection.Handle ?? throw new InvalidOperationException("SQLite connection has no handle.");
        Configure(db, DbConfigEnableLoadExtension, 0);
        Configure(db, DbConfigNoCheckpointOnClose, 1);
        Configure(db, DbConfigDefensive, 1);
        Configure(db, DbConfigTrustedSchema, 0);
        Configure(db, DbConfigEnableTrigger, 0);
        Configure(db, DbConfigEnableView, 0);

        // The only statement that sets anything. It changes this connection, not the database file, and runs before the
        // authorizer is installed. It does not read the schema, so it takes no lock.
        using (var command = _connection.CreateCommand())
        {
            command.CommandText = "PRAGMA query_only=ON";
            command.ExecuteNonQuery();
        }

        if (raw.sqlite3_set_authorizer(db, _authorizer, null) != raw.SQLITE_OK)
        {
            throw new InvalidOperationException("Could not install the SQLite authorizer.");
        }

        if (ScalarInt64(Statements.QueryOnly, CancellationToken.None) != 1)
        {
            throw new InvalidOperationException("PRAGMA query_only could not be enabled.");
        }
    }

    private static void Configure(sqlite3 db, int verb, int value)
    {
        var rc = raw.sqlite3_db_config(db, verb, value, out var actual);
        if (rc != raw.SQLITE_OK || actual != value)
        {
            throw new InvalidOperationException($"sqlite3_db_config({verb}, {value}) failed (rc {rc}, value {actual}).");
        }
    }

    private int Authorize(object userData, int action, string param0, string param1, string dbName, string trigger)
    {
        var allowed = action switch
        {
            ActionSelect or ActionRead => true,
            ActionTransaction => param0 is "BEGIN" or "COMMIT" or "ROLLBACK",
            ActionFunction => param1 is not null && !DeniedFunctions.Contains(param1),
            ActionPragma => IsAllowedPragma(param0, param1),
            _ => false,
        };
        if (!allowed)
        {
            DeniedActions++;
        }

        return allowed ? AuthOk : AuthDeny;
    }

    internal static bool IsAllowedPragma(string? name, string? argument)
    {
        if (name is null)
        {
            return false;
        }

        if (PragmasWithoutArgument.Contains(name))
        {
            return argument is null;
        }

        if (PragmasWithNameArgument.Contains(name))
        {
            return true;
        }

        if (name.Equals("integrity_check", StringComparison.OrdinalIgnoreCase) || name.Equals("quick_check", StringComparison.OrdinalIgnoreCase))
        {
            return argument is null || (argument.Length is > 0 and <= 5 && argument.All(char.IsAsciiDigit));
        }

        return false;
    }

    /// <summary>Runs an allowlisted statement and reads at most <paramref name="maxRows"/> rows.</summary>
    /// <exception cref="OperationCanceledException">The token was cancelled; the statement was interrupted.</exception>
    /// <exception cref="TimeLimitExceededException">The statement ran past <paramref name="timeLimit"/>.</exception>
    /// <exception cref="SqliteException">SQLite reported an error.</exception>
    public QueryResult Query(
        string sql, CancellationToken cancellationToken, TimeSpan? timeLimit = null, int maxRows = int.MaxValue,
        params (string Name, object Value)[] parameters)
    {
        if (!Statements.IsAllowed(sql))
        {
            throw new StatementNotAllowedException(sql);
        }

        cancellationToken.ThrowIfCancellationRequested();
        long? deadline = timeLimit is { } budget
            ? Stopwatch.GetTimestamp() + (long)(budget.TotalSeconds * Stopwatch.Frequency)
            : null;
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _commandTimeoutSeconds;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeLimit is { } t)
        {
            limit.CancelAfter(t);
        }

        var db = _connection.Handle!;
        using var registration = limit.Token.Register(() => raw.sqlite3_interrupt(db));

        // sqlite3_interrupt is a no-op when no statement is running, so a limit that expires
        // before the statement starts would be lost. Check it here, and let the progress handler
        // (also called from inside integrity_check) enforce the deadline while the statement runs.
        bool Expired() => limit.IsCancellationRequested || (deadline is { } d && Stopwatch.GetTimestamp() >= d);
        if (Expired())
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeLimitExceededException(timeLimit ?? TimeSpan.Zero);
        }

        delegate_progress progress = _ => Expired() ? 1 : 0;
        raw.sqlite3_progress_handler(db, ProgressInstructions, progress, null);
        var rows = new List<object?[]>();
        var truncated = false;
        try
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (rows.Count >= maxRows)
                {
                    truncated = true;
                    break;
                }

                var row = new object?[reader.FieldCount];
                for (var i = 0; i < row.Length; i++)
                {
                    row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }

                rows.Add(row);
            }
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == raw.SQLITE_INTERRUPT)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeLimitExceededException(timeLimit ?? TimeSpan.Zero);
        }
        finally
        {
            raw.sqlite3_progress_handler(db, 0, null, null);
            GC.KeepAlive(progress);
        }

        // An interrupt that lands after the last row still leaves a complete result; only report cancellation.
        cancellationToken.ThrowIfCancellationRequested();
        return new QueryResult(rows, truncated);
    }

    public long ScalarInt64(string sql, CancellationToken cancellationToken) =>
        Convert.ToInt64(Query(sql, cancellationToken, maxRows: 1).Rows[0][0], System.Globalization.CultureInfo.InvariantCulture);

    public string ScalarString(string sql, CancellationToken cancellationToken) =>
        Convert.ToString(Query(sql, cancellationToken, maxRows: 1).Rows[0][0], System.Globalization.CultureInfo.InvariantCulture) ?? "";

    /// <summary>
    /// Test hook: runs SQL without the allowlist so tests can prove the lower layers (authorizer, query_only, read-only
    /// open) still refuse writes. Internal; the inspector never calls it.
    /// </summary>
    internal void ExecuteWithoutAllowlistForTests(string sql)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = _commandTimeoutSeconds;
        command.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();
}

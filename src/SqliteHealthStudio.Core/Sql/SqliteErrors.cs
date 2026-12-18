using Microsoft.Data.Sqlite;

namespace SqliteHealthStudio.Core.Sql;

/// <summary>Turns SQLite error codes into explanations a person can act on.</summary>
internal static class SqliteErrors
{
    private const int Busy = 5;
    private const int Locked = 6;
    private const int ReadOnly = 8;
    private const int IoErr = 10;
    private const int Corrupt = 11;
    private const int CantOpen = 14;
    private const int Auth = 23;
    private const int NotADb = 26;

    private const int ReadOnlyRecovery = ReadOnly | (1 << 8);
    private const int ReadOnlyCantLock = ReadOnly | (2 << 8);
    private const int ReadOnlyRollback = ReadOnly | (3 << 8);
    private const int ReadOnlyCantInit = ReadOnly | (5 << 8);
    private const int ReadOnlyDirectory = ReadOnly | (6 << 8);

    public static bool IsLocked(SqliteException ex) => ex.SqliteErrorCode is Busy or Locked;

    public static bool IsCorrupt(SqliteException ex) => ex.SqliteErrorCode is Corrupt or NotADb;

    /// <summary>SQLite could not parse a CREATE statement in sqlite_schema (damaged, or syntax from a newer SQLite).</summary>
    public static bool IsMalformedSchema(SqliteException ex) =>
        ex.Message.Contains("malformed database schema", StringComparison.OrdinalIgnoreCase);

    public static string Describe(SqliteException ex)
    {
        var detail = $" (SQLite error {ex.SqliteExtendedErrorCode}: {Detail(ex)})";
        return (ex.SqliteErrorCode, ex.SqliteExtendedErrorCode) switch
        {
            (Busy or Locked, _) =>
                "The database is locked by another connection or process, and the lock was not released within the busy timeout. " +
                "Another program is probably writing to it. Try again when it has finished; this tool never breaks or steals locks." + detail,
            (Corrupt, _) =>
                "SQLite reports that the database file is malformed. Parts of it could not be read. " +
                "Work on a copy and restore from a backup if you have one; this tool does not attempt repairs." + detail,
            (NotADb, _) =>
                "SQLite does not recognise this file as a database. It may be encrypted (for example SQLCipher), " +
                "another file format, or badly damaged." + detail,
            (CantOpen, _) =>
                "SQLite could not open the file. Check that it exists and is readable. A WAL-mode database also needs its " +
                "-wal and -shm files, or permission to create them, unless it is opened as immutable." + detail,
            (ReadOnly, ReadOnlyRollback) =>
                "A hot rollback journal (-journal file) exists: a writer stopped in the middle of a transaction. " +
                "Only a connection with write access can roll it back, and this tool never writes. Open the database once " +
                "with its own application, or inspect a copy made with that application's backup procedure." + detail,
            (ReadOnly, ReadOnlyRecovery or ReadOnlyCantInit or ReadOnlyCantLock or ReadOnlyDirectory) =>
                "The WAL index (-shm file) could not be created or recovered without write access. This happens with WAL-mode " +
                "databases on read-only media or in read-only directories. Copy the database together with its -wal and -shm " +
                "files to a writable location, or use the immutable option if nothing can change the file." + detail,
            (Auth, _) =>
                "A statement was refused by the read-only safety checks. This is a bug in sqlite-health-studio; please report it." + detail,
            (IoErr, _) => "An I/O error occurred while reading the file." + detail,
            _ => "SQLite reported an error." + detail,
        };
    }

    private static string Detail(SqliteException ex)
    {
        // Microsoft.Data.Sqlite formats messages as "SQLite Error 5: 'database is locked'."
        var message = ex.Message;
        var start = message.IndexOf('\'', StringComparison.Ordinal);
        var end = message.LastIndexOf('\'');
        return start >= 0 && end > start ? message[(start + 1)..end] : message;
    }
}

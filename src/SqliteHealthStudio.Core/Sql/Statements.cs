using System.Globalization;
using System.Text.RegularExpressions;

namespace SqliteHealthStudio.Core.Sql;

/// <summary>
/// Every SQL statement the inspector runs. <see cref="ReadOnlySession"/> refuses anything that does not match this list,
/// so a programming mistake cannot send VACUUM, REINDEX, a write or a PRAGMA assignment to the inspected database.
/// </summary>
internal static partial class Statements
{
    public const string Begin = "BEGIN";
    public const string Rollback = "ROLLBACK";
    public const string SqliteVersion = "SELECT sqlite_version()";
    public const string CompileOptions = "PRAGMA compile_options";
    public const string QueryOnly = "PRAGMA query_only";
    public const string PageSize = "PRAGMA page_size";
    public const string PageCount = "PRAGMA page_count";
    public const string FreelistCount = "PRAGMA freelist_count";
    public const string JournalMode = "PRAGMA journal_mode";
    public const string AutoVacuum = "PRAGMA auto_vacuum";
    public const string Encoding = "PRAGMA encoding";
    public const string UserVersion = "PRAGMA user_version";
    public const string ApplicationId = "PRAGMA application_id";
    public const string SchemaVersion = "PRAGMA schema_version";
    public const string TableList = "PRAGMA table_list";
    public const string SchemaObjects = "SELECT type, name, tbl_name, sql FROM sqlite_schema ORDER BY type, name";
    public const string TableXInfo = "SELECT cid, name, type, \"notnull\", pk, hidden FROM pragma_table_xinfo(@name)";
    public const string IndexList = "SELECT seq, name, \"unique\", origin, partial FROM pragma_index_list(@name)";
    public const string IndexXInfo = "SELECT seqno, cid, name, \"desc\", coll, key FROM pragma_index_xinfo(@name)";
    public const string ForeignKeyList = "SELECT id, seq, \"table\", \"from\", \"to\", on_update, on_delete FROM pragma_foreign_key_list(@name)";
    public const string Dbstat =
        "SELECT name, COUNT(*), SUM(pgsize), SUM(payload), SUM(unused), SUM(ncell) FROM dbstat('main') GROUP BY name ORDER BY name";

    /// <summary>Prepares against dbstat without reading a page: fails with "no such table" when dbstat is missing.</summary>
    public const string DbstatProbe = "SELECT name FROM dbstat('main') LIMIT 0";

    // Schema comparison: the same PRAGMAs as above with the columns the comparison needs (defaults, MATCH).
    public const string TableColumns = "SELECT cid, name, type, \"notnull\", dflt_value, pk, hidden FROM pragma_table_xinfo(@name)";
    public const string ForeignKeyDetails =
        "SELECT id, seq, \"table\", \"from\", \"to\", on_update, on_delete, \"match\" FROM pragma_foreign_key_list(@name)";

    private static readonly HashSet<string> Fixed = new(StringComparer.Ordinal)
    {
        DbstatProbe, Begin, Rollback, SqliteVersion, CompileOptions, QueryOnly, PageSize, PageCount, FreelistCount, JournalMode,
        AutoVacuum, Encoding, UserVersion, ApplicationId, SchemaVersion, TableList, SchemaObjects, TableXInfo, IndexList,
        IndexXInfo, ForeignKeyList, Dbstat, TableColumns, ForeignKeyDetails,
    };

    public static string IntegrityCheck(int maxErrors) =>
        "PRAGMA integrity_check(" + maxErrors.ToString(CultureInfo.InvariantCulture) + ")";

    public static string QuickCheck(int maxErrors) =>
        "PRAGMA quick_check(" + maxErrors.ToString(CultureInfo.InvariantCulture) + ")";

    public static string ForeignKeyCheck(string table) => "PRAGMA foreign_key_check(" + QuoteIdentifier(table) + ")";

    public static string CountRows(string table) => "SELECT COUNT(*) FROM main." + QuoteIdentifier(table);

    /// <summary>Quotes an SQL identifier: wraps it in double quotes and doubles embedded quotes.</summary>
    public static string QuoteIdentifier(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Identifier contains a NUL character.", nameof(name));
        }

        return "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>True when <paramref name="sql"/> is one of the statements above (templates included).</summary>
    public static bool IsAllowed(string sql) =>
        Fixed.Contains(sql) || CheckTemplate().IsMatch(sql) || ForeignKeyCheckTemplate().IsMatch(sql) || CountTemplate().IsMatch(sql);

    [GeneratedRegex(@"\APRAGMA (?:integrity_check|quick_check)\([1-9][0-9]{0,4}\)\z", RegexOptions.CultureInvariant)]
    private static partial Regex CheckTemplate();

    [GeneratedRegex("\\APRAGMA foreign_key_check\\(\"(?:[^\"\\x00]|\"\")+\"\\)\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ForeignKeyCheckTemplate();

    [GeneratedRegex("\\ASELECT COUNT\\(\\*\\) FROM main\\.\"(?:[^\"\\x00]|\"\")+\"\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CountTemplate();
}

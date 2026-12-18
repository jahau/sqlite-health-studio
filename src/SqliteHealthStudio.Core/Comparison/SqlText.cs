using System.Text;

namespace SqliteHealthStudio.Core.Comparison;

/// <summary>Normalizes SQL text from <c>sqlite_schema</c> for display and comparison. Never parses or runs it.</summary>
public static class SqlText
{
    /// <summary>
    /// Removes comments, collapses runs of whitespace outside string literals and quoted identifiers into one space (none
    /// after an opening or before a closing parenthesis), and drops trailing semicolons. Letter case, quoting and everything
    /// inside literals are kept.
    /// </summary>
    public static string Normalize(string? sql) => Scan(sql, compact: false);

    /// <summary>
    /// <see cref="Normalize"/>, and also drops the spaces next to parentheses, commas and semicolons, so that
    /// <c>t (a, b)</c> and <c>t(a,b)</c> compare equal. Used only to decide whether two statements differ.
    /// </summary>
    public static string ComparisonKey(string? sql) => Scan(sql, compact: true);

    private static string Scan(string? sql, bool compact)
    {
        if (string.IsNullOrEmpty(sql))
        {
            return "";
        }

        var sb = new StringBuilder(sql.Length);
        var pendingSpace = false;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (IsSqlWhitespace(c))
            {
                pendingSpace = true;
                i++;
                continue;
            }

            if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                var end = sql.IndexOf('\n', i);
                i = end < 0 ? sql.Length : end + 1;
                pendingSpace = true;
                continue;
            }

            if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 2;
                pendingSpace = true;
                continue;
            }

            var tight = compact ? IsTight(sb.Length > 0 ? sb[^1] : ' ') || IsTight(c) : (sb.Length > 0 && sb[^1] == '(') || c == ')';
            if (pendingSpace && sb.Length > 0 && !tight)
            {
                sb.Append(' ');
            }

            pendingSpace = false;
            if (c is '\'' or '"' or '`' or '[')
            {
                var close = c == '[' ? ']' : c;
                var start = i++;
                while (i < sql.Length)
                {
                    if (sql[i] == close)
                    {
                        if (close != ']' && i + 1 < sql.Length && sql[i + 1] == close)
                        {
                            i += 2;
                            continue;
                        }

                        i++;
                        break;
                    }

                    i++;
                }

                sb.Append(sql, start, i - start);
                continue;
            }

            sb.Append(c);
            i++;
        }

        while (sb.Length > 0 && (sb[^1] == ';' || sb[^1] == ' '))
        {
            sb.Length--;
        }

        return sb.ToString();
    }

    // SQLite's own whitespace (tokenize.c); other Unicode spaces can be part of an identifier.
    private static bool IsSqlWhitespace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    private static bool IsTight(char c) => c is '(' or ')' or ',' or ';';
}

/// <summary>SQLite identifier helpers: matching the way SQLite does, and quoting for display.</summary>
public static class SqlNames
{
    /// <summary>
    /// The key SQLite matches names by: ASCII letters fold to lower case, everything else is compared exactly
    /// (SQLite does not fold non-ASCII letters, so <c>Ä</c> and <c>ä</c> are different names).
    /// </summary>
    public static string Key(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return string.Create(name.Length, name, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var c = source[i];
                span[i] = c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
            }
        });
    }

    /// <summary>Sorts by <see cref="Key"/>, then ordinally, so the order is the same on every platform and culture.</summary>
    public static IComparer<string> Comparer { get; } = Comparer<string>.Create((a, b) =>
    {
        var byKey = string.CompareOrdinal(Key(a), Key(b));
        return byKey != 0 ? byKey : string.CompareOrdinal(a, b);
    });

    /// <summary>The name as is when it is a plain identifier, otherwise in double quotes with embedded quotes doubled.</summary>
    public static string Display(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var plain = name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
                    name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
        return plain ? name : "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}

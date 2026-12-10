using System.Text;

namespace SqliteHealthStudio.Core.Sql;

/// <summary>Builds SQLite URI filenames (<c>file:...?mode=ro</c>) for read-only opening.</summary>
internal static class SqliteUri
{
    public static string ForReadOnly(string path, bool immutable)
    {
        var full = Path.GetFullPath(path).Replace('\\', '/');
        var sb = new StringBuilder("file://");
        if (!full.StartsWith('/'))
        {
            // Windows drive path: file:///C:/dir/db.sqlite
            sb.Append('/');
        }

        foreach (var b in Encoding.UTF8.GetBytes(full))
        {
            var c = (char)b;
            if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_' or '.' or '~' or '/' or ':')
            {
                sb.Append(c);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            }
        }

        sb.Append("?mode=ro");
        if (immutable)
        {
            sb.Append("&immutable=1");
        }

        return sb.ToString();
    }
}

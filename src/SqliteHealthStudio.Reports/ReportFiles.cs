using System.Text;

namespace SqliteHealthStudio.Reports;

/// <summary>Writes report files, refusing to overwrite the inspected database or its side files.</summary>
public static class ReportFiles
{
    public static bool IsDatabaseOrSideFile(string outputPath, string databasePath)
    {
        var output = Path.GetFullPath(outputPath);
        var database = Path.GetFullPath(databasePath);
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return new[] { "", "-wal", "-shm", "-journal" }.Any(suffix => string.Equals(output, database + suffix, comparison));
    }

    /// <summary>Writes UTF-8 without BOM.</summary>
    /// <exception cref="InvalidOperationException">The output path is the database or one of its side files.</exception>
    public static void Write(string outputPath, string content, string databasePath)
    {
        if (IsDatabaseOrSideFile(outputPath, databasePath))
        {
            throw new InvalidOperationException("Refusing to write a report over the inspected database or its side files.");
        }

        File.WriteAllText(outputPath, content, new UTF8Encoding(false));
    }

    /// <summary>Writes UTF-8 without BOM, refusing to overwrite any of <paramref name="databasePaths"/> or their side files.</summary>
    /// <exception cref="InvalidOperationException">The output path is one of the databases or one of their side files.</exception>
    public static void Write(string outputPath, string content, IReadOnlyList<string> databasePaths)
    {
        ArgumentNullException.ThrowIfNull(databasePaths);
        if (databasePaths.Any(database => IsDatabaseOrSideFile(outputPath, database)))
        {
            throw new InvalidOperationException("Refusing to write over a compared database or its side files.");
        }

        File.WriteAllText(outputPath, content, new UTF8Encoding(false));
    }
}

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
}

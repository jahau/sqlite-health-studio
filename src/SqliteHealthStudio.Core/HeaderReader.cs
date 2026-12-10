using System.Buffers.Binary;
using System.Text;

namespace SqliteHealthStudio.Core;

/// <summary>Reads the 100-byte SQLite database header straight from the file, without SQLite.</summary>
public static class HeaderReader
{
    public const int HeaderSize = 100;

    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("SQLite format 3\0");

    public enum Result
    {
        Ok,
        EmptyFile,
        TooShort,
        NotSqlite,
        Unreadable,
    }

    /// <summary>Reads the header. Opens the file for reading only and lets other processes keep reading and writing it.</summary>
    public static Result TryRead(string path, out DatabaseHeader? header, out string? error)
    {
        header = null;
        error = null;
        var buffer = new byte[HeaderSize];
        int read;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
            read = stream.ReadAtLeast(buffer, HeaderSize, throwOnEndOfStream: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return Result.Unreadable;
        }

        if (read == 0)
        {
            return Result.EmptyFile;
        }

        if (read < HeaderSize)
        {
            return buffer.AsSpan(0, Math.Min(read, Magic.Length)).SequenceEqual(Magic.AsSpan(0, Math.Min(read, Magic.Length)))
                ? Result.TooShort
                : Result.NotSqlite;
        }

        return Parse(buffer, out header);
    }

    public static Result Parse(ReadOnlySpan<byte> bytes, out DatabaseHeader? header)
    {
        header = null;
        if (bytes.Length < HeaderSize)
        {
            return Result.TooShort;
        }

        if (!bytes[..Magic.Length].SequenceEqual(Magic))
        {
            return Result.NotSqlite;
        }

        var rawPageSize = BinaryPrimitives.ReadUInt16BigEndian(bytes[16..]);
        var pageSize = rawPageSize == 1 ? 65536 : rawPageSize;
        var changeCounter = BinaryPrimitives.ReadUInt32BigEndian(bytes[24..]);
        var versionValidFor = BinaryPrimitives.ReadUInt32BigEndian(bytes[92..]);
        var pageCount = BinaryPrimitives.ReadUInt32BigEndian(bytes[28..]);
        header = new DatabaseHeader
        {
            PageSize = pageSize,
            WriteVersion = bytes[18],
            ReadVersion = bytes[19],
            ReservedBytesPerPage = bytes[20],
            FileChangeCounter = changeCounter,
            PageCount = pageCount,
            // The in-header size is only trusted when it is non-zero and was written by a SQLite that maintains it.
            PageCountValid = pageCount != 0 && versionValidFor == changeCounter,
            FirstFreelistTrunkPage = BinaryPrimitives.ReadUInt32BigEndian(bytes[32..]),
            FreelistPageCount = BinaryPrimitives.ReadUInt32BigEndian(bytes[36..]),
            SchemaCookie = BinaryPrimitives.ReadUInt32BigEndian(bytes[40..]),
            SchemaFormat = BinaryPrimitives.ReadUInt32BigEndian(bytes[44..]),
            AutoVacuum = BinaryPrimitives.ReadUInt32BigEndian(bytes[52..]) != 0,
            TextEncoding = BinaryPrimitives.ReadUInt32BigEndian(bytes[56..]) switch
            {
                0 => "unset",
                1 => "UTF-8",
                2 => "UTF-16le",
                3 => "UTF-16be",
                var other => "unknown (" + other.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")",
            },
            UserVersion = BinaryPrimitives.ReadInt32BigEndian(bytes[60..]),
            IncrementalVacuum = BinaryPrimitives.ReadUInt32BigEndian(bytes[64..]) != 0,
            ApplicationId = BinaryPrimitives.ReadInt32BigEndian(bytes[68..]),
            WriterSqliteVersionNumber = BinaryPrimitives.ReadUInt32BigEndian(bytes[96..]),
        };
        return Result.Ok;
    }

    /// <summary>Formats a SQLITE_VERSION_NUMBER such as 3046001 as 3.46.1.</summary>
    public static string FormatVersionNumber(uint number) =>
        number == 0 ? "unknown" : $"{number / 1_000_000}.{number / 1000 % 1000}.{number % 1000}";
}

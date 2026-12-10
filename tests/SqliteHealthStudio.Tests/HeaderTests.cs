using SqliteHealthStudio.Core;

namespace SqliteHealthStudio.Tests;

public class HeaderTests
{
    [Fact]
    public void ParsesTheHeaderOfARealDatabase()
    {
        using var dir = new TempDir();
        var path = Fixtures.Create(dir.File("h.sqlite"), "PRAGMA page_size=8192; PRAGMA user_version=42; PRAGMA application_id=1234; CREATE TABLE t(a);");
        Assert.Equal(HeaderReader.Result.Ok, HeaderReader.TryRead(path, out var header, out _));
        Assert.NotNull(header);
        Assert.Equal(8192, header.PageSize);
        Assert.Equal(42, header.UserVersion);
        Assert.Equal(1234, header.ApplicationId);
        Assert.Equal("UTF-8", header.TextEncoding);
        Assert.True(header.PageCountValid);
        Assert.Equal(new FileInfo(path).Length, header.PageCount * (long)header.PageSize);
        Assert.False(header.IsWalMode);
        Assert.StartsWith("3.", HeaderReader.FormatVersionNumber(header.WriterSqliteVersionNumber), StringComparison.Ordinal);
    }

    [Fact]
    public void PageSizeOneMeans65536()
    {
        var bytes = new byte[100];
        "SQLite format 3\0"u8.CopyTo(bytes);
        bytes[16] = 0;
        bytes[17] = 1;
        Assert.Equal(HeaderReader.Result.Ok, HeaderReader.Parse(bytes, out var header));
        Assert.Equal(65536, header!.PageSize);
    }

    [Fact]
    public void RejectsOtherFiles()
    {
        Assert.Equal(HeaderReader.Result.NotSqlite, HeaderReader.Parse(new byte[100], out _));
        Assert.Equal(HeaderReader.Result.TooShort, HeaderReader.Parse(new byte[10], out _));
        Assert.Equal("3.46.1", HeaderReader.FormatVersionNumber(3046001));
    }
}

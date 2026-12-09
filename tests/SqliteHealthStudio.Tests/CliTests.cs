using System.Text.Json;

namespace SqliteHealthStudio.Tests;

public class CliTests
{
    private static (int Exit, string Out, string Err) Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = Cli.Cli.Run(args, stdout, stderr, TestContext.Current.CancellationToken);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    [Fact]
    public void ExitCodesFollowTheResult()
    {
        using var dir = new TempDir();
        Assert.Equal(Cli.Cli.ExitOk, Run(Fixtures.Healthy(dir.File("h.sqlite"))).Exit);
        Assert.Equal(Cli.Cli.ExitProblems, Run("inspect", Fixtures.WithFindings(dir.File("f.sqlite"))).Exit);
        Assert.Equal(Cli.Cli.ExitUnreadable, Run(dir.File("missing.sqlite")).Exit);
        Assert.Equal(Cli.Cli.ExitUsage, Run().Exit);
        Assert.Equal(Cli.Cli.ExitUsage, Run("--bogus").Exit);
        Assert.Equal(Cli.Cli.ExitUsage, Run("a.sqlite", "--max-errors", "0").Exit);
        Assert.Equal(Cli.Cli.ExitUsage, Run("a.sqlite", "--time-limit").Exit);
        Assert.Equal(Cli.Cli.ExitOk, Run("--version").Exit);
    }

    [Fact]
    public void WritesReports()
    {
        using var dir = new TempDir();
        var db = Fixtures.WithFindings(dir.File("f.sqlite"));
        var (exit, output, _) = Run(db, "--html", dir.File("r.html"), "--json", dir.File("r.json"), "--quick", "--deterministic");
        Assert.Equal(Cli.Cli.ExitProblems, exit);
        Assert.Contains("SHS-IDX-001", output, StringComparison.Ordinal);
        Assert.Contains("quick_check", output, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(File.ReadAllText(dir.File("r.json")));
        Assert.Equal("quick", json.RootElement.GetProperty("inspection").GetProperty("integrity").GetProperty("mode").GetString());
        Assert.StartsWith("<!DOCTYPE html>", File.ReadAllText(dir.File("r.html")), StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesToWriteOverTheDatabase()
    {
        using var dir = new TempDir();
        var db = Fixtures.Healthy(dir.File("h.sqlite"));
        var before = FileFingerprint.Of(db);
        Assert.Equal(Cli.Cli.ExitUsage, Run(db, "--html", db).Exit);
        Assert.Equal(Cli.Cli.ExitUsage, Run(db, "--json", db + "-wal").Exit);
        Assert.Equal(before, FileFingerprint.Of(db));
        Assert.False(File.Exists(db + "-wal"));
    }

    [Fact]
    public void PrintsTheSchema()
    {
        var (exit, output, _) = Run("schema");
        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal("sqlite-health-studio inspection report", doc.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public void CommittedDemoDatabaseInspects()
    {
        var demo = Path.Combine(Repo.Root, "examples", "demo.sqlite");
        var before = FileFingerprint.Of(demo);
        var (exit, output, _) = Run(demo, "--deterministic");
        Assert.Equal(Cli.Cli.ExitProblems, exit);
        Assert.Contains("integrity_check found no errors", output, StringComparison.Ordinal);
        Assert.Equal(before, FileFingerprint.Of(demo));
    }
}

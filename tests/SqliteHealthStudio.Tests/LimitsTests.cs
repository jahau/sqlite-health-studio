using SqliteHealthStudio.Core;

namespace SqliteHealthStudio.Tests;

/// <summary>Time limits, row limits and cancellation on a database large enough for them to matter.</summary>
public class LimitsTests(LargeDatabase large) : IClassFixture<LargeDatabase>
{
    // A limit that has always run out by the time a statement would start, so the result does not
    // depend on how fast the machine is.
    private static readonly TimeSpan AlreadyExpired = TimeSpan.FromTicks(1);

    [Fact]
    public void LargeDatabaseInspectsFully()
    {
        var report = new DatabaseInspector().Inspect(large.Path, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(CheckStatus.Ok, report.Integrity.Status);
        Assert.Equal(60_000, report.Schema.Tables.Single().RowCount);
        Assert.True(report.Settings!.PageCount > 5000, $"only {report.Settings.PageCount} pages");
        Assert.False(report.Cancelled);
    }

    [Fact]
    public void IntegrityCheckStopsAtTheTimeLimit()
    {
        var report = new DatabaseInspector().Inspect(large.Path, new InspectionOptions { IntegrityTimeLimit = AlreadyExpired },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(CheckStatus.TimedOut, report.Integrity.Status);
        Assert.Contains("time limit", report.Integrity.Message, StringComparison.Ordinal);
        Assert.Equal(OverallStatus.Incomplete, report.Status);
        // Later checks still ran.
        Assert.Equal(CheckStatus.Ok, report.ForeignKeys.Status);
        Assert.Equal(60_000, report.Schema.Tables.Single().RowCount);
    }

    [Fact]
    public void RowCountsAndSizeBreakdownStopAtTheirLimits()
    {
        var report = new DatabaseInspector().Inspect(large.Path,
            new InspectionOptions { RowCountTimeLimit = AlreadyExpired, SizeBreakdownTimeLimit = AlreadyExpired, IntegrityCheck = IntegrityCheckMode.Skip },
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(RowCountState.TimedOut, report.Schema.Tables.Single().RowCountState);
        Assert.Null(report.Schema.Tables.Single().RowCount);
        Assert.Equal(CheckStatus.TimedOut, report.Schema.Status);
        Assert.Equal(report.Engine!.DbstatAvailable ? CheckStatus.TimedOut : CheckStatus.NotSupported, report.Storage.Breakdown.Status);
        Assert.Equal(CheckStatus.Skipped, report.Integrity.Status);
        Assert.Equal(OverallStatus.Incomplete, report.Status);
    }

    [Fact]
    public void CancellationStopsTheCheckInProgressAndTheRest()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        // Cancel as the integrity check (step 5) starts. A timed cancel (e.g. after 1 ms) races
        // with how fast the runner is, so cancel at a known point instead.
        var progress = new SyncProgress<InspectionProgress>(p =>
        {
            if (p.Step == 5)
            {
                cts.Cancel();
            }
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var report = new DatabaseInspector().Inspect(large.Path, new InspectionOptions(), progress, cts.Token);

        Assert.True(report.Cancelled);
        Assert.Equal(OverallStatus.Incomplete, report.Status);
        Assert.Equal(CheckStatus.Cancelled, report.Integrity.Status);
        Assert.Equal(CheckStatus.Cancelled, report.Storage.Breakdown.Status);
        Assert.StartsWith("Cancelled", report.Summary, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task CancelledBeforeStartReturnsQuickly()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var report = await new DatabaseInspector().InspectAsync(large.Path, cancellationToken: cts.Token);
        Assert.True(report.Cancelled);
        Assert.Equal(OverallStatus.Incomplete, report.Status);
        Assert.Equal(CheckStatus.Cancelled, report.Open.Status);
    }

    [Fact]
    public void ProgressReportsEverySteps()
    {
        var steps = new List<int>();
        new DatabaseInspector().Inspect(large.Path, new InspectionOptions { IntegrityCheck = IntegrityCheckMode.Quick },
            new SyncProgress<InspectionProgress>(p => steps.Add(p.Step)), TestContext.Current.CancellationToken);
        Assert.Equal(Enumerable.Range(1, 8), steps);
    }
}

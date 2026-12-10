using Kodemancer.Core.Delivery;

namespace Kodemancer.Core.Tests.Delivery;

public sealed class SpendLogTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("km-spend-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string LogPath => Path.Combine(_dir, "state", "M2.spend.jsonl");

    private static SpendEntry Call(string? task, long input, long output, decimal usd) =>
        new(DateTimeOffset.UnixEpoch, "M2", task, "executor", "conn", "model-x", input, output, usd);

    [Fact]
    public void Read_MissingFile_IsZero()
    {
        var s = SpendLog.Read(LogPath).Value;
        Assert.Equal(SpendTotals.Zero, s.Spec);
        Assert.Empty(s.PerTask);
    }

    [Fact]
    public void AppendRead_SumsPerTaskAndSpec_IncludingNullTask()
    {
        SpendLog.Append(LogPath, Call("T01", 100, 10, 0.10m));
        SpendLog.Append(LogPath, Call("T01", 50, 5, 0.05m));
        SpendLog.Append(LogPath, Call(null, 7, 1, 0.01m));
        var s = SpendLog.Read(LogPath).Value;
        Assert.Equal(new SpendTotals(2, 150, 15, 0.15m), s.ForTask("T01"));
        Assert.Equal(new SpendTotals(3, 157, 16, 0.16m), s.Spec);
        Assert.Equal(SpendTotals.Zero, s.ForTask("T02"));
        Assert.Equal(0, s.SkippedLines);
        Assert.Equal(3, File.ReadAllLines(LogPath).Length);
    }

    [Fact]
    public void Read_SeveralModels_TotalsPerModelAcrossTasksAndRoles()
    {
        // M3-03: the lane's tokens per model, every role and task (and spec-level calls) included.
        SpendLog.Append(LogPath, Call("T01", 100, 10, 0.10m));
        SpendLog.Append(LogPath, Call("T02", 50, 5, 0.05m) with { Role = "reviewer", Model = "model-y" });
        SpendLog.Append(LogPath, Call(null, 7, 1, 0.01m));
        SpendLog.Append(LogPath, Call(null, 3, 2, 0.02m) with { Role = "planner", Model = "model-y" });

        var s = SpendLog.Read(LogPath).Value;

        Assert.Equal(2, s.PerModel.Count);
        Assert.Equal(new SpendTotals(2, 107, 11, 0.11m), s.PerModel["model-x"]);
        Assert.Equal(new SpendTotals(2, 53, 7, 0.07m), s.PerModel["model-y"]);
        Assert.Equal(s.Spec.Calls, s.PerModel.Values.Sum(t => t.Calls));
    }

    [Fact]
    public void Read_MissingFile_HasNoModels() => Assert.Empty(SpendLog.Read(LogPath).Value.PerModel);

    [Fact]
    public void Read_TruncatedLastLine_IsSkippedAndCounted()
    {
        SpendLog.Append(LogPath, Call("T01", 100, 10, 0.10m));
        File.AppendAllText(LogPath, """{"timestamp":"1970-01-01T00:00:00+00:00","spec":"M2","ta""");
        var s = SpendLog.Read(LogPath).Value;
        Assert.Equal(1, s.Spec.Calls);
        Assert.Equal(1, s.SkippedLines);
    }

    [Fact]
    public void Append_AfterTruncatedLine_StartsANewLineAndIsCounted()
    {
        SpendLog.Append(LogPath, Call("T01", 100, 10, 0.10m));
        File.AppendAllText(LogPath, """{"timestamp":"1970""");
        SpendLog.Append(LogPath, Call("T01", 1, 1, 0.01m));
        var s = SpendLog.Read(LogPath).Value;
        Assert.Equal(new SpendTotals(2, 101, 11, 0.11m), s.ForTask("T01"));
        Assert.Equal(1, s.SkippedLines);
    }

    [Fact]
    public void Read_EntryWithNullTask_RoundTripsAsSpecLevel()
    {
        SpendLog.Append(LogPath, Call(null, 3, 2, 0.5m));
        var line = File.ReadAllLines(LogPath).Single();
        Assert.Contains("\"task\":null", line, StringComparison.Ordinal);
        var s = SpendLog.Read(LogPath).Value;
        Assert.Equal(1, s.Spec.Calls);
        Assert.Empty(s.PerTask);
        Assert.Equal(0, s.SkippedLines);
    }

    [Fact]
    public void Append_PathUnderAFile_IsIoError()
    {
        File.WriteAllText(Path.Combine(_dir, "blocker"), "x");
        var r = SpendLog.Append(Path.Combine(_dir, "blocker", "x.jsonl"), Call("T01", 1, 1, 1m));
        Assert.Equal(DeliveryCodes.IoError, r.Error.Code);
    }

    /// <summary>A budget check or <c>status</c> reading while a call is recorded must not make the append fail (record lost).</summary>
    [Fact]
    public void Append_WhileReadsRunConcurrently_LosesNoRecord()
    {
        const int records = 200;
        SpendLog.Append(LogPath, Call("T01", 1, 1, 0.01m));
        using var stop = new CancellationTokenSource();
        var readErrors = 0;
        var reader = new Thread(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                if (!SpendLog.Read(LogPath).IsSuccess)
                {
                    Interlocked.Increment(ref readErrors);
                }
            }
        });
        reader.Start();
        var appendErrors = Enumerable.Range(1, records - 1).Count(_ => !SpendLog.Append(LogPath, Call("T01", 1, 1, 0.01m)).IsSuccess);
        stop.Cancel();
        Assert.True(reader.Join(TimeSpan.FromSeconds(30)));
        Assert.Equal(0, appendErrors);
        Assert.Equal(0, readErrors);
        var s = SpendLog.Read(LogPath).Value;
        Assert.Equal(records, s.Spec.Calls);
        Assert.Equal(0, s.SkippedLines);
    }
}

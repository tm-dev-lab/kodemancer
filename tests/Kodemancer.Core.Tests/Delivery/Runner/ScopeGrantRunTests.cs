using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M3-34: "Allow these files" through the runner: persisted with the answer, given to the task's sessions, its reviewer and its receipt only.</summary>
public sealed class ScopeGrantRunTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");
    private static readonly TaskDocument T2 = RunnerFixture.Doc("T2", TaskTier.Normal, "T1");

    private readonly RunnerFixture _fx = new();

    public ScopeGrantRunTests() => _fx.Approve("T1", "T2");

    public void Dispose() => _fx.Dispose();

    private static RunnerOptions Options => new() { Clock = () => Now };

    private Task<RunReport> Run(params TaskDocument[] docs) =>
        _fx.Runner(Options).RunAsync(RunnerFixture.Spec, docs.Select(d => RunnerFixture.Task(d)).ToArray(), CancellationToken.None);

    private static ExecutorOutcome AskForScope(params string[] paths) => new(ExecutorEnd.NeedsYou, "needs_scope")
    {
        NeedsYou = NeedsYouKind.NeedsScope,
        Result = RunnerFixture.Result() with { NeedsScope = new ScopeRequest(paths, "the guide must change") },
        Detail = string.Join(", ", paths) + ": the guide must change",
    };

    private async Task ParkAsking(params string[] paths)
    {
        _fx.Executor.Script.Enqueue(_ => AskForScope(paths));
        var parked = await Run(T1);
        Assert.Equal((RunEnd.NeedsYou, "needs_scope"), (parked.End, parked.Code));
    }

    [Fact]
    public async Task Unblock_AllowFiles_PersistsTheGrantWithTheAnswer()
    {
        await ParkAsking("docs/api.md", ".git/config");

        var answered = _fx.Runner(Options).Unblock(RunnerFixture.Spec, T1, Unblock.AllowFilesId, null);

        Assert.True(answered.IsSuccess, answered.ToString());
        var saved = _fx.TaskState("T1"); // read back from the state file: what a killed process leaves
        Assert.Equal(DeliveryTaskStatus.InProgress, saved.Status);
        Assert.Equal(Now, Assert.Single(saved.ScopeGrants).At);
        Assert.Equal(["docs/api.md"], ScopeGrants.Granted(saved));
        Assert.Empty(_fx.TaskState("T2").ScopeGrants);
    }

    [Fact]
    public async Task Run_AfterAGrant_ANewRunGivesTheSessionTheGrantAndTheReviewerAndReceiptKnow()
    {
        await ParkAsking("docs/api.md");
        Assert.True(_fx.Runner(Options).Unblock(RunnerFixture.Spec, T1, Unblock.AllowFilesId, null).IsSuccess);

        // A new runner over the saved state, as after a kill or an app restart.
        var report = await Run(T1, T2);

        Assert.Equal(RunEnd.Completed, report.End);
        var t1Sessions = _fx.Executor.Calls.Where(c => c.Request.Brief.Task.Id == "T1").ToList();
        Assert.Empty(t1Sessions[0].Request.Brief.Granted); // before the answer
        Assert.Equal(["docs/api.md"], t1Sessions[^1].Request.Brief.Granted);
        Assert.All(_fx.Executor.Calls.Where(c => c.Request.Brief.Task.Id == "T2"), c => Assert.Empty(c.Request.Brief.Granted));
        var review = _fx.Reviewer.Calls.Single(r => r.Task.Id == "T1");
        Assert.Contains("Files outside the task's scope that the human allowed for this task", review.ExecutorClaims, StringComparison.Ordinal);
        Assert.Contains("- docs/api.md", review.ExecutorClaims, StringComparison.Ordinal);
        Assert.Equal(["docs/api.md"], Receipt("T1").AllowedByPerson);
        Assert.Empty(Receipt("T2").AllowedByPerson);
    }

    [Fact]
    public async Task Run_AfterAGrantThenARejection_TheReworkKeepsTheGrant()
    {
        await ParkAsking("docs/api.md");
        Assert.True(_fx.Runner(Options).Unblock(RunnerFixture.Spec, T1, Unblock.AllowFilesId, null).IsSuccess);
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);

        Assert.Equal(RunEnd.Completed, (await Run(T1)).End);

        var sessions = _fx.Executor.Calls.Skip(1).ToList();
        Assert.True(sessions.Count >= 2);
        Assert.All(sessions, c => Assert.Equal(["docs/api.md"], c.Request.Brief.Granted));
    }

    [Fact]
    public async Task Unblock_AllowFiles_WhenEveryPathIsProtected_IsRefusedAndNothingChanges()
    {
        await ParkAsking(".github/workflows/ci.yml");

        var refused = _fx.Runner(Options).Unblock(RunnerFixture.Spec, T1, Unblock.AllowFilesId, null);

        Assert.Equal(ScopeGrants.NothingToGrant, refused.Error.Code);
        Assert.Equal(DeliveryTaskStatus.NeedsYou, _fx.TaskState("T1").Status);
        Assert.Empty(_fx.TaskState("T1").ScopeGrants);
    }

    private Receipt Receipt(string taskId)
    {
        var commit = _fx.IntegrationCommit(taskId)!;
        var bytes = GitTreeReader.ReadFile(_fx.Main, commit, $".kodemancer/specs/{RunnerFixture.Spec}/receipts/{taskId}.json").Value!;
        return Kodemancer.Core.Delivery.Receipt.FromJson(bytes).Value;
    }
}

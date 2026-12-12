using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M3-03: the runner's events (order, raised after the durable write) and the persisted phase, across kills.</summary>
public sealed class DeliveryEventsTests : IDisposable
{
    private readonly RunnerFixture _fx = new();
    private readonly Recorder _events;

    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1");

    public DeliveryEventsTests()
    {
        _fx.Approve("T1");
        _events = new Recorder(_fx);
    }

    public void Dispose() => _fx.Dispose();

    private Task<RunReport> Run(RunnerOptions? options = null, Action<string>? integrationCrash = null, SpecDocument? spec = null) =>
        _fx.Runner((options ?? new RunnerOptions()) with { Events = _events }, integrationCrash)
            .RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None, spec);

    private static Action<string> CrashOnceAt(string point)
    {
        var crashed = false;
        return p =>
        {
            if (p == point && !crashed)
            {
                crashed = true;
                throw new InvalidOperationException("killed at " + p);
            }
        };
    }

    [Fact]
    public async Task Run_HappyPath_RaisesEachEventInOrderAfterItsWrite()
    {
        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(
        [
            "phase T1 IN_PROGRESS EXECUTING", "attempt T1 1", "phase T1 IN_PROGRESS PROVING", "proof T1 0 start", "proof T1 0 passed",
            "phase T1 IN_REVIEW REVIEWING", "review T1 start", "spend T1 reviewer", "phase T1 APPROVED REVIEWING", "verdict T1 approved",
            "phase T1 INTEGRATING INTEGRATING", "phase T1 DONE -", "integrated T1", "spec COMPLETED",
            "ended waits_for_you", // M3-22h: the run's hand-off waits for the person (no base to deliver to here)
        ], _events.Lines);
        // Each task event was raised once its state was durable: the listener's reload matched it every time.
        Assert.Empty(_events.Mismatches);
    }

    [Fact]
    public async Task Run_RejectionThenRetry_RaisesTheVerdictAndTheNextAttempt()
    {
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        var lines = _events.Lines;
        var verdict = lines.IndexOf("verdict T1 changes_requested F-1");
        Assert.True(verdict > 0, string.Join(" | ", lines));
        Assert.Equal(["phase T1 CHANGES_REQUESTED EXECUTING", "verdict T1 changes_requested F-1", "phase T1 IN_PROGRESS EXECUTING", "attempt T1 2"],
            lines.Skip(verdict - 1).Take(4));
        Assert.Contains("verdict T1 approved", lines);
        Assert.Empty(_events.Mismatches);
    }

    [Fact]
    public async Task Run_OldAcceptanceWait_ClearedByTheRun_KeepsThePhase_M3_37()
    {
        // A wait Supervised wrote before it left v1: the run accepts it itself, and the Board hears the wait end.
        var options = new RunnerOptions { Events = _events };
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options with { CrashPoint = RunnerFixture.CrashOnceAt(RunnerCrashPoints.AfterReviewPersisted) }));
        _fx.ToOldAcceptanceWait("T1");
        _events.Clear();

        Assert.Equal(RunEnd.Completed, (await Run(options)).End);

        var cleared = _events.Lines.IndexOf("cleared T1 Acceptance awaiting_acceptance");
        Assert.True(cleared >= 0, string.Join(" | ", _events.Lines));
        Assert.Equal("phase T1 APPROVED REVIEWING", _events.Lines[cleared + 1]);
        Assert.Empty(_events.Mismatches);
    }

    [Fact]
    public async Task Run_LastRejection_RaisesNeedsYouWithTheBlockCode()
    {
        _fx.Reviewer.Script.Enqueue(_fx.Reviewer.Reject);

        var report = await Run(new RunnerOptions { MaxAttempts = 1, AutoRetry = false });

        Assert.Equal(RunEnd.Blocked, report.End);
        // The block write raises its own events; the verdict follows that write; the spec status comes last.
        Assert.Equal(["phase T1 BLOCKED REVIEWING", "needs T1 - rejections", "verdict T1 changes_requested F-1", "spec BLOCKED"],
            _events.Lines.TakeLast(4));
        Assert.Equal(TaskPhase.Reviewing, _fx.TaskState("T1").Phase);
    }

    [Fact]
    public async Task Run_FinalVerification_RaisesProofAndReviewWithoutATaskId()
    {
        var spec = new SpecDocument(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "", [new GlobalCriterion("G1", "It works")], []);

        var report = await Run(new RunnerOptions { FinalVerification = true }, spec: spec);

        Assert.Equal(RunnerCodes.FinalPassed, report.Code);
        var integrated = _events.Lines.IndexOf("integrated T1");
        Assert.Equal(["final start 1", "final copy ready", "proof - 0 start", "proof - 0 passed", "review - start", "spend - final_verification",
            "verdict - passed", "spec COMPLETED", "ended waits_for_you"], _events.Lines.Skip(integrated + 1));
    }

    [Fact]
    public async Task Run_FinalVerification_SavesWhenTheCheckStarted_M3_22h()
    {
        var spec = new SpecDocument(RunnerFixture.Spec, "Spec", SpecStatus.InProgress, "", "", "", [new GlobalCriterion("G1", "It works")], []);

        await Run(new RunnerOptions { FinalVerification = true }, spec: spec);

        var final = _fx.State().Final!;
        Assert.NotNull(final.StartedAt);
        Assert.True(final.StartedAt <= final.At);
        Assert.Equal(final.StartedAt, _events.Started.Single());
    }

    [Theory]
    [InlineData(RunnerCrashPoints.AfterAttemptStarted, DTS.InProgress, TaskPhase.Executing, "phase T1 IN_PROGRESS PROVING")]
    [InlineData(RunnerCrashPoints.AfterExecutorPersisted, DTS.InProgress, TaskPhase.Proving, "phase T1 IN_PROGRESS EXECUTING")]
    [InlineData(RunnerCrashPoints.AfterProofPersisted, DTS.InReview, TaskPhase.Reviewing, "phase T1 IN_REVIEW PROVING")]
    [InlineData(RunnerCrashPoints.AfterReviewPersisted, DTS.Approved, TaskPhase.Reviewing, "phase T1 INTEGRATING INTEGRATING")]
    [InlineData(IntegrationCrashPoints.AfterIntegratingPersisted, DTS.Integrating, TaskPhase.Integrating, "phase T1 DONE -")]
    [InlineData(IntegrationCrashPoints.AfterRefAdvanced, DTS.Integrating, TaskPhase.Integrating, "phase T1 DONE -")]
    [InlineData(IntegrationCrashPoints.AfterDonePersisted, DTS.Done, null, null)]
    public async Task Run_KilledThenResumed_PhaseIsPersistedAndRight(string point, DTS status, TaskPhase? phase, string? firstMove)
    {
        var integration = IntegrationCrashPoints.All.Contains(point);
        var options = new RunnerOptions { CrashPoint = integration ? null : CrashOnceAt(point) };
        var integrationCrash = integration ? CrashOnceAt(point) : null;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(options, integrationCrash));

        // A reopened app reads the column from the file alone.
        Assert.Equal((status, phase), (_fx.TaskState("T1").Status, _fx.TaskState("T1").Phase));
        _events.Clear();

        var report = await Run(options, integrationCrash);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal((DTS.Done, (TaskPhase?)null), (_fx.TaskState("T1").Status, _fx.TaskState("T1").Phase));
        // The resumed run redraws what it does again: the executor reruns, a resumed review proves the HEAD again.
        Assert.Equal(firstMove, _events.Lines.FirstOrDefault(l => l.StartsWith("phase", StringComparison.Ordinal)));
        Assert.Equal(["spec COMPLETED", "ended waits_for_you"], _events.Lines[^2..]);
        Assert.Empty(_events.Mismatches);
    }

    [Fact]
    public async Task Run_KilledAfterTheRefMoved_ReconcileMarksDoneAndRaisesIntegrated()
    {
        var crash = CrashOnceAt(IntegrationCrashPoints.AfterRefAdvanced);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(null, crash));
        _events.Clear();

        await Run(null, crash);

        // DLV-001: Git has the commit, so the reconcile step's MarkDone is the write that raises these.
        Assert.Equal(["phase T1 DONE -", "integrated T1", "spec COMPLETED", "ended waits_for_you"], _events.Lines);
    }

    [Fact]
    public async Task Run_ListenerThrows_RunCompletesAndTheFailureIsAWarning()
    {
        _events.Throw = true;

        var report = await Run();

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Equal(DTS.Done, _fx.TaskState("T1").Status);
        Assert.NotNull(_fx.IntegrationCommit("T1"));
        var failures = report.Warnings.Where(w => w.Code == DeliveryEventCodes.ListenerFailed).ToList();
        Assert.Equal(_events.Lines.Count, failures.Count); // every failed publish is reported, none swallowed
        Assert.Contains("TaskPhaseChanged: InvalidOperationException", failures[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_NoListener_StillRuns()
    {
        var report = await _fx.Runner().RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(T1)], CancellationToken.None);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.DoesNotContain(report.Warnings, w => w.Code == DeliveryEventCodes.ListenerFailed);
    }

    /// <summary>Records events as short lines; on each task event it reloads the state and notes any mismatch (raised too early).</summary>
    private sealed class Recorder(RunnerFixture fx) : IDeliveryEvents
    {
        private readonly List<string> _lines = [];

        public List<string> Lines => [.. _lines];

        public List<string> Mismatches { get; } = [];

        public bool Throw { get; set; }

        public List<DateTimeOffset> Started { get; } = [];

        public void Clear() => _lines.Clear();

        public void Publish(DeliveryEvent e)
        {
            if (e is SessionStarted or SessionStep)
                return; // M3-22j: who is working changes no state (SessionEventsRunTests)
            _lines.Add(Line(e));
            if (e is FinalCheckStarted started)
                Started.Add(started.At);
            if (e is TaskPhaseChanged p && fx.TaskState(p.TaskId) is var t && (t.Status != p.Status || t.Phase != p.Phase))
                Mismatches.Add($"{Line(e)} but the file has {t.Status} {t.Phase}");
            if (Throw)
                throw new InvalidOperationException("listener failed");
        }

        private static string Line(DeliveryEvent e) => e switch
        {
            TaskPhaseChanged p => $"phase {p.TaskId} {Code(p.Status)} {(p.Phase is { } ph ? Code(ph) : "-")}",
            AttemptStarted a => $"attempt {a.TaskId} {a.Number}",
            ProofEntryStarted s => $"proof {s.TaskId ?? "-"} {s.Index} start",
            ProofEntryFinished f => $"proof {f.TaskId ?? "-"} {f.Index} {f.Outcome}",
            ReviewStarted r => $"review {r.TaskId ?? "-"} start",
            ReviewVerdictGiven v => $"verdict {v.TaskId ?? "-"} {v.Verdict}{string.Concat(v.OpenFindings.Select(f => " " + f))}",
            Integrated i => $"integrated {i.TaskId}",
            NeedsYouRaised n => $"needs {n.TaskId ?? "-"} {n.Kind?.ToString() ?? "-"} {n.Code}",
            NeedsYouCleared c => $"cleared {c.TaskId ?? "-"} {c.Kind?.ToString() ?? "-"} {c.Code}",
            SpecStatusChanged s => $"spec {Code(s.Status)}",
            SpendAppended s => $"spend {s.TaskId ?? "-"} {s.Role}",
            FinalCheckStarted f => $"final start {f.Attempt}",
            FinalCopyReady => "final copy ready",
            FeatureEnded f => $"ended {DeliveryEventCodes.Of(f.Ending)}",
            _ => e.GetType().Name,
        };

        private static string Code<T>(T value)
            where T : struct, Enum => DeliveryEventCodes.Of(value).ToUpperInvariant();
    }
}

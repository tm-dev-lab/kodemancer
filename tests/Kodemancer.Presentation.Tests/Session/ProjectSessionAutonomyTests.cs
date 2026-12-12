using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Session;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Session;

/// <summary>M3-24 in the app's host: the global Pause (9), the consent refusal (0) and the queue going on past a parked feature (7).</summary>
public sealed class ProjectSessionAutonomyTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static readonly string[] SetupCommands = ["installer add pkg"];

    private readonly SessionSandbox _box = new();
    private readonly QueuedDispatcher _ui = new();

    public void Dispose() => _box.Dispose();

    private static DeliverySettings AutonomousFor(string autonomousSpec, string spec) =>
        new(spec) { Autonomy = spec == autonomousSpec ? AutonomyMode.Autonomous : AutonomyMode.Guided };

    [Fact]
    public async Task Pause_WhileIdle_NothingStartsUntilResumed_M3_24()
    {
        _box.Approve("021");
        await using var session = _box.Session(_ui);

        Assert.True(session.Pause().Value.Paused);
        Assert.True(ProjectPause.IsPaused(_box.Paths));
        session.Start("021");
        await session.Completion;
        _ui.Drain();

        Assert.Equal(AutonomyCodes.Paused, session.Status.Error?.Code);
        Assert.True(session.Status.Paused);
        Assert.NotEqual(SpecStatus.Completed, _box.State("021").Status);
        Assert.False(_box.AnyLockLive());
    }

    [Fact]
    public async Task Pause_WhileRunning_StopsAtASafePointThenResumeGoesOnWithTheQueue_M3_24()
    {
        _box.Approve("021");
        _box.Approve("022");
        _box.Gate.Arm();
        await using var session = _box.Session(_ui);
        var seen = new SessionRecorder(session, _ui);
        session.Start("021");
        await _box.Gate.Entered;
        await _ui.DrainUntil(() => seen.Reached(SessionPhase.Running), "Running");

        Assert.True(session.Pause().Value.Paused);
        _box.Gate.Open();
        await session.Completion;
        _ui.Drain();

        Assert.Equal(SessionPhase.Idle, seen.Last!.Phase);
        Assert.True(seen.Last.Paused);
        Assert.Equal(RunEnd.Cancelled, seen.Last.LastReport?.End);
        Assert.NotEqual(SpecStatus.Completed, _box.State("022").Status); // the queue did not move
        Assert.False(_box.AnyLockLive());

        Assert.False(session.Resume().Value.Paused);
        await session.Completion;
        _ui.Drain();

        Assert.False(ProjectPause.IsPaused(_box.Paths));
        Assert.Equal(SpecStatus.Completed, _box.State("021").Status); // resumed where it stopped
        Assert.Equal(SpecStatus.Completed, _box.State("022").Status); // then the queue went on
    }

    [Fact]
    public async Task Start_AutonomousWithoutConsent_RefusedWithItsCode_M3_24()
    {
        _box.Approve("021");
        await using var session = _box.Session(_ui, spec => AutonomousFor("021", spec));

        session.Start("021");
        await session.Completion;
        _ui.Drain();

        Assert.Equal(AutonomyCodes.ConsentMissing, session.Status.Error?.Code);
    }

    [Fact]
    public async Task Start_AutonomousInAskMode_RunsFullAutoAndDeniesTheDangerousCommandAlone_M3_24()
    {
        _box.Approve("021");
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, 50m)).IsSuccess);
        _box.Override = request =>
        {
            var key = FakeKey.From(request);
            if (key is not { Role: FakeRole.Executor, TaskId: "T1" })
                return null;
            var commands = key.Calls.Count(c => c == "run_command");
            return commands switch
            {
                0 => SessionSandbox.Call("run_command", new { command = "git status" }),
                1 => SessionSandbox.Call("run_command", new { command = "dotnet run --project tools/gen" }), // a doubt: runs (F-04)
                2 => SessionSandbox.Call("run_command", new { command = "git push origin main" }),
                _ => null,
            };
        };
        // Ask mode would ask the human for every command; Autonomous forces Full auto (1).
        await using var session = _box.Session(_ui, spec => new DeliverySettings(spec) { Mode = PermissionMode.Ask, Autonomy = AutonomyMode.Autonomous });
        var seen = new SessionRecorder(session, _ui);

        session.Start("021");
        await session.Completion;
        _ui.Drain();

        Assert.Empty(seen.Permissions.OfType<PermissionRequested>());
        var state = _box.State("021");
        Assert.Equal(SpecStatus.Completed, state.Status);
        var denied = Assert.Single(state.Tasks.Single(t => t.TaskId == "T1").DecidedAlone, d => d.Kind == DecisionKind.CommandDenied);
        Assert.Equal(AutonomyCodes.DangerousCommand, denied.Reason);
        Assert.Contains("git push origin main", denied.Details);
        // F-04: the interpreter ran unattended, announced and not denied.
        Assert.Contains(seen.Permissions.OfType<CommandAutoApproved>(),
            e => e.Command.Contains("dotnet run", StringComparison.Ordinal) && e.JudgeReason?.Contains("Autonomous mode", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task Start_FeatureConsentRecorded_TheAppsGuidedRunGoesAutonomous_M3_24()
    {
        _box.Approve("021");
        // The switch recorded this (the app's settings stay Guided; the consent alone makes the run Autonomous).
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "021", "Ana", Now, 50m)).IsSuccess);
        _box.Override = request => FakeKey.From(request) is { Role: FakeRole.Executor, TaskId: "T1" } key
            && !key.Calls.Contains("run_command")
            ? SessionSandbox.Call("run_command", new { command = "git push origin main" })
            : null;
        await using var session = _box.Session(_ui, spec => new DeliverySettings(spec) { Mode = PermissionMode.Ask });
        var seen = new SessionRecorder(session, _ui);

        session.Start("021");
        await session.Completion;
        _ui.Drain();

        // Ask mode would have asked the human; Autonomous denied the dangerous command alone and the feature finished.
        Assert.Empty(seen.Permissions.OfType<PermissionRequested>());
        var state = _box.State("021");
        Assert.Equal(SpecStatus.Completed, state.Status);
        Assert.Contains(state.Tasks.Single(t => t.TaskId == "T1").DecidedAlone, d => d.Kind == DecisionKind.CommandDenied);
    }

    [Fact]
    public async Task Start_ConsentWithdrawnMidRun_StopsAtTheNextSafePointThenTheNextRunIsGuided_ReviewF03()
    {
        _box.Approve("021");
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "021", "Ana", Now, null)).IsSuccess);
        var withdrawn = false;
        _box.Override = request =>
        {
            // The user switches back to Guided while T1's executor works.
            if (!withdrawn && FakeKey.From(request) is { Role: FakeRole.Executor, TaskId: "T1" })
            {
                withdrawn = true;
                Assert.Null(AutonomyConsents.Withdraw(_box.Paths, ConsentScope.Feature, "021"));
            }
            return null;
        };
        await using var session = _box.Session(_ui);

        session.Start("021");
        await session.Completion;
        _ui.Drain();

        // The session already running was not cut; the review (the next session) did not start Autonomous.
        var report = session.Status.LastReport;
        Assert.Equal((RunEnd.Stopped, AutonomyCodes.Withdrawn, "T1"), (report?.End, report?.Code, report?.TaskId));
        Assert.Null(session.Status.Error); // a plain stop, not a refusal
        var state = _box.State("021");
        Assert.Null(state.Parked); // not parked: the feature keeps its place
        Assert.Equal(DeliveryTaskStatus.InReview, state.Tasks.Single(t => t.TaskId == "T1").Status); // work kept
        Assert.False(_box.AnyLockLive());

        session.Start("021"); // the next run follows the switch: Guided
        await session.Completion;
        _ui.Drain();

        Assert.Equal(SpecStatus.Completed, _box.State("021").Status);
    }

    [Fact]
    public async Task Start_ConsentAcceptedAgainMidRun_StopsThenTheRestartUsesTheNewLimit_ReviewF05()
    {
        _box.Approve("021");
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "021", "Ana", Now, 50m)).IsSuccess);
        var again = false;
        _box.Override = request =>
        {
            // The user switches to Guided and back on with another limit while T1's executor works.
            if (!again && FakeKey.From(request) is { Role: FakeRole.Executor, TaskId: "T1" })
            {
                again = true;
                Assert.Null(AutonomyConsents.Withdraw(_box.Paths, ConsentScope.Feature, "021"));
                Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "021", "Ana", Now.AddMinutes(1), 0.000001m)).IsSuccess);
            }
            return null;
        };
        await using var session = _box.Session(_ui);

        session.Start("021");
        await session.Completion;
        _ui.Drain();

        var stopped = session.Status.LastReport;
        Assert.Equal((RunEnd.Stopped, AutonomyCodes.Withdrawn, "T1"), (stopped?.End, stopped?.Code, stopped?.TaskId));

        session.Start("021"); // the restart runs under the new consent: its tiny limit is the cap now
        await session.Completion;
        _ui.Drain();

        var restarted = session.Status.LastReport;
        Assert.Equal(RunnerCodes.SpecBudget, restarted?.Code);
        Assert.NotEqual(SpecStatus.Completed, _box.State("021").Status);
    }

    [Fact]
    public async Task Start_AutonomousFeatureParked_QueueGoesOnWithTheNext_M3_24()
    {
        _box.Approve("021");
        _box.Approve("022");
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "021", "Ana", Now, 50m)).IsSuccess);
        var asked = false;
        _box.Override = request =>
        {
            // 021's first executor turn asks for an administrator step: the app never runs it, so the feature has no way out alone.
            if (asked || FakeKey.From(request) is not { Role: FakeRole.Executor, TaskId: "T1" })
                return null;
            asked = true;
            return SessionSandbox.Call("request_host_setup", new
            {
                what = "a system package",
                why = "export needs it",
                origin = "build log: lib not found",
                commands = SetupCommands,
                scope = "machine",
                verify_command = "pkg --version",
            });
        };
        await using var session = _box.Session(_ui, spec => AutonomousFor("021", spec));

        session.Start("021");
        await session.Completion;
        _ui.Drain();

        var parked = _box.State("021");
        Assert.NotNull(parked.Parked);
        Assert.Contains(parked.Tasks, t => t.Status == DeliveryTaskStatus.NeedsYou);
        Assert.Equal(SpecStatus.Completed, _box.State("022").Status); // (7) the queue went on
        Assert.Equal("022", session.Status.SpecId);
        Assert.False(_box.AnyLockLive());
    }

    /// <summary>
    /// Review F-01: the final verification's budget stop parks the feature with no task waiting. Nobody answered it, so the
    /// session must not take it as answered and run it again and again (an endless loop that starved the queue). Once its
    /// limit is raised it is answered and goes on next.
    /// </summary>
    [Fact]
    public async Task Start_FinalVerificationStopsAtTheLimit_ParkedOnceNotRunAgainUntilAnswered_ReviewF01()
    {
        _box.Approve("022");
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "022", "Ana", Now, 1m)).IsSuccess);
        var spent = false;
        _box.Override = request =>
        {
            // While T1 is reviewed the feature's spend passes its $1.00 limit: T1 still finishes, the final verification stops.
            if (!spent && FakeKey.From(request) is { Role: FakeRole.Reviewer, TaskId: "T1" })
            {
                spent = true;
                Assert.True(SpendLog.Append(_box.Paths.SpendFile("022"), new SpendEntry(Now, "022", "T1", "reviewer", "c", "m", 1, 1, 5m)).IsSuccess);
            }
            return null;
        };
        await using var session = _box.Session(_ui, spec => new DeliverySettings(spec) { FinalVerification = true });
        var seen = new SessionRecorder(session, _ui);

        session.Start("022");
        // Bounded: before the fix this never ended (the parked feature was chosen again after every park).
        await session.Completion.WaitAsync(TimeSpan.FromSeconds(60));
        _ui.Drain();

        var state = _box.State("022");
        Assert.Equal((RunnerCodes.SpecBudget, (string?)null), (state.Parked?.Code, state.Parked?.TaskId));
        Assert.All(state.Tasks, t => Assert.Equal(DeliveryTaskStatus.Done, t.Status)); // no task waits
        Assert.Equal([SessionPhase.Opening, SessionPhase.Running, SessionPhase.Idle], seen.Phases); // one run, not again and again
        Assert.Equal((RunEnd.NeedsYou, RunnerCodes.SpecBudget), (session.Status.LastReport?.End, session.Status.LastReport?.Code));
        Assert.False(_box.AnyLockLive());
        Assert.Null(QueueOrder.NextApproved(_box.Paths).Value);

        // A real answer: the limit raised above what it spent. It goes on next.
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "022", "Ana", Now.AddMinutes(1), 50m)).IsSuccess);
        Assert.Equal("022", QueueOrder.NextApproved(_box.Paths).Value);
    }

    [Fact]
    public async Task CliDeliver_PausedMidRun_StopsAtTheNextSafePointWithItsCode_F05()
    {
        _box.Approve("021");
        var paused = false;
        _box.Override = request =>
        {
            // The user pauses (in the app) while the command line delivers T1 of 021.
            if (!paused && FakeKey.From(request) is { Role: FakeRole.Executor, TaskId: "T1" })
            {
                paused = true;
                Assert.Null(ProjectPause.Pause(_box.Paths, Now));
            }
            return null;
        };

        var report = await _box.CliDeliver("021");

        // The executor session already running was not cut; the review (the next session) and T2 did not start.
        Assert.Equal((RunEnd.Stopped, AutonomyCodes.Paused, "T1"), (report.End, report.Code, report.TaskId));
        var state = _box.State("021");
        Assert.Equal(DeliveryTaskStatus.InReview, state.Tasks.Single(t => t.TaskId == "T1").Status);
        Assert.Equal(DeliveryTaskStatus.Todo, state.Tasks.Single(t => t.TaskId == "T2").Status);
        Assert.False(_box.AnyLockLive());
        // And a new deliver refuses to start while paused, coded.
        var refused = DeliveryService.Prepare(_box.Host(), _box.Root, new DeliverySettings("021"), _box.ConfigPath, ProjectSessionOptions.DefaultCatalog);
        Assert.Equal(AutonomyCodes.Paused, refused.Error.Code);
    }

    [Fact]
    public void Prepare_AutonomousWithAnUnpricedModel_RefusedUpFrontWithItsCode_F06()
    {
        _box.Approve("021");
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, 50m)).IsSuccess);
        File.WriteAllText(_box.ConfigPath, File.ReadAllText(_box.ConfigPath).Replace("gpt-5-mini", "house-model-without-prices", StringComparison.Ordinal));

        var autonomous = DeliveryService.Prepare(_box.Host(), _box.Root, new DeliverySettings("021") { Autonomy = AutonomyMode.Autonomous }, _box.ConfigPath,
            ProjectSessionOptions.DefaultCatalog);
        var guided = DeliveryService.Prepare(_box.Host(), _box.Root, new DeliverySettings("021"), _box.ConfigPath, ProjectSessionOptions.DefaultCatalog);

        Assert.Equal(AutonomyCodes.NeedsPricedModel, autonomous.Error.Code);
        Assert.Contains("house-model-without-prices", autonomous.Error.Message, StringComparison.Ordinal);
        Assert.True(guided.IsSuccess, guided.IsSuccess ? null : guided.Error.Message); // other modes are not concerned
        guided.Value.Dispose();
        Assert.Null(_box.State("021").Parked); // refused before anything ran: nothing parked
    }

    [Fact]
    public void Prepare_AutonomousWithAnUnpricedModelAndNoLimit_RunsWithItsSpendUnknown()
    {
        // Owner, 2026-12-10: without any cap there is nothing to measure, so prices are not required.
        _box.Approve("021");
        Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, null)).IsSuccess);
        File.WriteAllText(_box.ConfigPath, File.ReadAllText(_box.ConfigPath).Replace("gpt-5-mini", "house-model-without-prices", StringComparison.Ordinal));

        var uncapped = DeliveryService.Prepare(_box.Host(), _box.Root, new DeliverySettings("021") { Autonomy = AutonomyMode.Autonomous }, _box.ConfigPath,
            ProjectSessionOptions.DefaultCatalog);
        var capped = DeliveryService.Prepare(_box.Host(), _box.Root, new DeliverySettings("021") { Autonomy = AutonomyMode.Autonomous, MaxUsd = 5m },
            _box.ConfigPath, ProjectSessionOptions.DefaultCatalog);

        Assert.True(uncapped.IsSuccess, uncapped.IsSuccess ? null : uncapped.Error.Message);
        uncapped.Value.Dispose();
        Assert.Equal(AutonomyCodes.NeedsPricedModel, capped.Error.Code); // an explicit cap needs prices again
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Plan_Autonomous_SelfApprovesOnlyWithTheUsersConsent_M3_24(bool consented)
    {
        if (consented)
            Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "030", "Ana", Now, 50m)).IsSuccess);
        // The example task's proof and setup (M3-22a) are on the allowed list, so the consent is the only thing that can hold the plan.
        using (var main = GitRepository.Open(_box.Root).Value) // the settings are keyed by the folder as Git names it
        {
            var store = ProjectPolicy.StoreFor(_box.Host(), main.WorkingDirectory!);
            Assert.True(store.TryAddAllowed("project-check *"));
            Assert.True(store.TryAddAllowed("project-fetch-deps"));
        }
        var planned = false;
        _box.Override = _ =>
        {
            if (planned)
                return ScriptedTurn.FromText("Plan written.");
            planned = true;
            return SessionSandbox.Call("write_plan", new
            {
                spec = PlannerPrompt.ExampleSpec.ReplaceLineEndings("\n").Replace("id: report-export", "id: 030", StringComparison.Ordinal),
                tasks = new[] { PlannerPrompt.ExampleTask.ReplaceLineEndings("\n") },
                try_it = Eval.AppEvalScript.TryIt,
            });
        };

        var ran = await PlanService.RunAsync(_box.Host(), new PlanRequest(_box.Root, "030")
        {
            Task = "export reports",
            Autonomy = AutonomyMode.Autonomous,
            ConfigPath = _box.ConfigPath,
        }, ProjectSessionOptions.DefaultCatalog, null, CancellationToken.None);

        Assert.True(ran.IsSuccess, ran.IsSuccess ? null : ran.Error.Message);
        var result = ran.Value;
        Assert.Equal(PlannerEnd.Planned, result.Outcome.End);
        if (consented)
        {
            Assert.Equal(ApprovalKind.SelfApprove, result.Decision!.Kind);
            Assert.NotNull(result.SelfApproved?.Committed);
        }
        else
        {
            // Deviation 11: without consent, Autonomous does not approve alone; the plan waits, coded.
            Assert.Equal(ApprovalKind.WaitForApprove, result.Decision!.Kind);
            Assert.Equal([AutonomyCodes.ConsentMissing], result.Decision.Reasons.Select(r => r.Code));
            Assert.Null(result.SelfApproved);
            Assert.Null(new StateStore(_box.Paths).Load("030").Value.State);
        }
    }
}

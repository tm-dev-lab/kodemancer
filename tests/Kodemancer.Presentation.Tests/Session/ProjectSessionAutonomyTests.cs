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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Plan_Autonomous_SelfApprovesOnlyWithTheUsersConsent_M3_24(bool consented)
    {
        if (consented)
            Assert.True(AutonomyConsents.Record(_box.Paths, new AutonomyConsent(ConsentScope.Feature, "030", "Ana", Now, 50m)).IsSuccess);
        // The example task's proof is on the allowed list, so the consent is the only thing that can hold the plan.
        using (var main = GitRepository.Open(_box.Root).Value) // the settings are keyed by the folder as Git names it
            Assert.True(ProjectPolicy.StoreFor(_box.Host(), main.WorkingDirectory!).TryAddAllowed("project-check *"));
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

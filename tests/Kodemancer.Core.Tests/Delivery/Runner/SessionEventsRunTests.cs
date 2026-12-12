using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-22j (gap5/BoardWhoIsWorking): every builder and reviewer session says who works (try, model, its display name, effort, the
/// role's skills) before it runs, and each tool call's start as a step code, the task's own proof by its index.
/// </summary>
public sealed class SessionEventsRunTests : IDisposable
{
    private static readonly TaskDocument T1 = RunnerFixture.Doc("T1") with { Skills = ["api-build", "api-review"] };
    private static readonly TaskSkill Builder = new("api-build", "Write handlers.") { Role = SkillRole.Builder, Hash = "b1" };
    private static readonly TaskSkill Reviewer = new("api-review", "Check handlers.") { Role = SkillRole.Reviewer, Hash = "r1" };

    private readonly RunnerFixture _fx = new();
    private readonly List<DeliveryEvent> _events = [];

    public void Dispose() => _fx.Dispose();

    private sealed class Sink(List<DeliveryEvent> events) : IDeliveryEvents
    {
        public void Publish(DeliveryEvent e) => events.Add(e);
    }

    private async Task<RunReport> Run()
    {
        var current = _fx.Store.Load(RunnerFixture.Spec).Value;
        var state = new SpecState
        {
            SpecId = RunnerFixture.Spec,
            Status = SpecStatus.InProgress,
            Tasks = [new TaskState { TaskId = "T1", ApprovalHash = "h" }],
            SkillHashes = new Dictionary<string, string> { ["api-build"] = "b1", ["api-review"] = "r1" },
        };
        Assert.True(_fx.Store.Save(state, current.Hash).IsSuccess);
        return await _fx.Runner(new RunnerOptions { Events = new Sink(_events) })
            .RunAsync(RunnerFixture.Spec, [new RunTask(T1, "h", [Builder, Reviewer])], CancellationToken.None);
    }

    [Fact]
    public async Task Run_BuilderAndReviewer_EachSessionSaysWhoWorks()
    {
        _fx.Executor.Efforts = _ => Effort.High;
        _fx.Executor.Names = _ => "Haiku 5.5";
        _fx.Reviewer.Binding = ("opus-id", "Opus 5.5", Effort.Medium);

        Assert.Equal(RunEnd.Completed, (await Run()).End);

        var started = _events.OfType<SessionStarted>().ToList();
        Assert.Equal([SessionRole.Builder, SessionRole.Reviewer], started.Select(s => s.Role));
        var builder = started[0];
        Assert.Equal((1, "model-normal", "Haiku 5.5", Effort.High, Kodemancer.Core.Binding.Tier.Standard),
            (builder.Attempt, builder.Model, builder.ModelName, builder.Effort, builder.Tier));
        Assert.Equal(["api-build"], builder.Skills);
        var reviewer = started[1];
        Assert.Equal(("opus-id", "Opus 5.5", Effort.Medium), (reviewer.Model, reviewer.ModelName, reviewer.Effort));
        Assert.Equal(["api-review"], reviewer.Skills);
        // Raised just before each session: the builder's after its attempt is saved, the reviewer's after the review starts.
        Assert.True(_events.IndexOf(builder) > _events.FindIndex(e => e is AttemptStarted));
        Assert.Equal(_events.FindIndex(e => e is ReviewStarted) + 1, _events.IndexOf(reviewer));
    }

    [Fact]
    public async Task Run_SessionToolCalls_RaiseStepCodes_TheProofByItsIndex()
    {
        _fx.Executor.Script.Enqueue(request =>
        {
            request.OnLoop!(new LoopEvent.ToolStarted("a", "read_file", null));
            request.OnLoop!(new LoopEvent.ToolStarted("b", "run_command", "  dotnet test "));
            request.OnLoop!(new LoopEvent.ToolStarted("c", "run_command", "git status"));
            request.OnLoop!(new LoopEvent.ToolCalled("c", "run_command", "", "ok", null, 1, null, null)); // not a start: no step
            request.OnLoop!(new LoopEvent.ToolStarted("d", "web_fetch", null));
            return _fx.Executor.Work(request);
        });

        Assert.Equal(RunEnd.Completed, (await Run()).End);

        var steps = _events.OfType<SessionStep>().ToList();
        Assert.Equal([(StepKind.Read, (int?)null), (StepKind.RunProof, 0), (StepKind.RunCommand, null), (StepKind.Other, null)],
            steps.Select(s => (s.Kind, s.ProofIndex)));
        Assert.All(steps, s => Assert.Equal((SessionRole.Builder, "T1"), (s.Role, s.TaskId)));
        Assert.NotNull(_fx.Reviewer.Calls.Single().OnLoop); // the reviewer's tool calls are steps too
    }

    [Theory]
    [InlineData("read_file", StepKind.Read)]
    [InlineData("list_dir", StepKind.Read)]
    [InlineData("search", StepKind.Search)]
    [InlineData("diff_file", StepKind.ReadChanges)]
    [InlineData("write_file", StepKind.Change)]
    [InlineData("str_replace", StepKind.Change)]
    [InlineData("apply_patch", StepKind.Change)]
    [InlineData("submit_result", StepKind.Submit)]
    [InlineData("request_host_setup", StepKind.AskSetup)]
    [InlineData("something_new", StepKind.Other)]
    public void Classify_Tool_GivesItsKind(string tool, StepKind kind) =>
        Assert.Equal((kind, (int?)null), SessionSteps.Classify(tool, null, ["npm test"]));

    [Fact]
    public void Classify_Command_TheProofLineOnlyWhenEqual()
    {
        IReadOnlyList<string> proof = ["npm run build", "npm test -- cart"];

        Assert.Equal((StepKind.RunProof, (int?)1), SessionSteps.Classify("run_command", "npm test -- cart", proof));
        Assert.Equal((StepKind.RunCommand, (int?)null), SessionSteps.Classify("run_command", "npm test", proof));
        Assert.Equal((StepKind.RunCommand, (int?)null), SessionSteps.Classify("run_command", null, proof));
    }

    /// <summary>Review N5: the call's command reaches Classify redacted; a proof line holding a secret-like token still matches.</summary>
    [Fact]
    public void Classify_ProofLineWithASecret_MatchesAfterRedaction()
    {
        var line = "OPENAI_API_KEY=" + "sk-" + "test0123456789abcdefghijklmnop npm test -- cart";
        IReadOnlyList<string> proof = ["npm run build", line];
        var command = LogTail.Redacted(line);
        Assert.NotEqual(line, command); // the token is really redacted on the way

        Assert.Equal((StepKind.RunProof, (int?)1), SessionSteps.Classify("run_command", command, proof));
    }
}

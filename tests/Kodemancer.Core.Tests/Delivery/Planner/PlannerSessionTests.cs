using System.Text.Json;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Delivery.Planner;

public sealed class PlannerSessionTests : IDisposable
{
    private readonly TempWorkspace _ws = new();
    private readonly List<Tier> _resolved = [];

    public void Dispose() => _ws.Dispose();

    private static ScriptedTurn Call(string name, object args) =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, name, JsonSerializer.Serialize(args))]);

    private static ScriptedTurn WritePlan(params string[] tasks) => Call("write_plan", WritePlanToolTests.Plan(tasks));

    private static ScriptedTurn Done() => ScriptedTurn.FromText("Plan written.");

    private (PlannerSession Session, FakeModelBackend Backend) Session(params ScriptedTurn[] turns)
    {
        var backend = new FakeModelBackend(turns);
        var model = new ResolvedModel(Tier.Deep, "deep", "planner-model", null, ProtocolFamily.ChatCompletions, "lab", backend);
        return (new PlannerSession(t => { _resolved.Add(t); return model; }), backend);
    }

    private PlannerRequest Request(IReadOnlyList<PlanAnswer>? answers = null, bool decide = false, string text = "Add report export.") =>
        new(_ws.Root, "S1", text, answers, decide);

    private PlannerState? State() => new PlannerStore(new DeliveryPaths(_ws.Root), "S1").Load().Value;

    [Fact]
    public async Task RunAsync_ValidPlan_PlannedOnDeepTierWithSnapshotAndNoApproval_RPL036()
    {
        _ws.Write("README.md", "hello");
        var (session, backend) = Session(WritePlan(WritePlanToolTests.Task()), Done());
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Equal([Tier.Deep], _resolved);
        Assert.Equal(["T01"], r.Report!.Order);
        Assert.Equal(PlannerPrompt.Full, backend.Requests[0].Messages[0].Text);
        var opening = backend.Requests[0].Messages[1].Text;
        Assert.Contains("## State snapshot (from the app)", opening, StringComparison.Ordinal);
        Assert.Contains("README at the repository root: yes", opening, StringComparison.Ordinal);
        Assert.Contains("Add report export.", opening, StringComparison.Ordinal);
        Assert.Equal(PlannerPhase.Checked, State()!.Phase);
        Assert.Equal(1, State()!.Turns);
        Assert.True(File.Exists(_ws.PathOf(".kodemancer/.gitignore")));
        Assert.Equal(2, File.ReadAllLines(new DeliveryPaths(_ws.Root).SpendFile("S1")).Count(l => l.Contains("\"role\":\"planner\"", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RunAsync_OffersReadOnlyToolsWritePlanAndQuestions_NeverRunCommand_RPL002()
    {
        var (session, backend) = Session(Call("run_command", new { command = "ls" }), WritePlan(WritePlanToolTests.Task()), Done());
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Equal(["ask_questions", "list_dir", "read_file", "search", "write_plan"], backend.Requests[0].Tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.True(backend.Requests[1].Messages.SelectMany(m => m.Parts.OfType<ToolResultPart>()).Single().IsError);
    }

    [Fact]
    public async Task RunAsync_Questions_NeedsYouThenAnswersContinueWithoutTheQuestionTool_RPL033()
    {
        var (first, _) = Session(Call("ask_questions", new { questions = new[] { PlanQuestionsTests.Question() } }), ScriptedTurn.FromText("Asked."));
        var asked = await first.RunAsync(Request(), default);
        Assert.Equal(PlannerEnd.NeedsYou, asked.End);
        Assert.Equal("Q1", Assert.Single(asked.Questions).Id);
        Assert.Equal(PlannerPhase.AwaitingAnswers, State()!.Phase);

        var (waiting, idle) = Session();
        Assert.Equal(PlannerEnd.NeedsYou, (await waiting.RunAsync(Request(), default)).End);
        var wrong = await waiting.RunAsync(Request([new("Q1", "z")]), default);
        Assert.Equal(PlannerCodes.AnswerInvalid, wrong.Code);
        Assert.Equal(0, idle.TurnsPlayed);

        var (second, backend) = Session(WritePlan(WritePlanToolTests.Task()), Done());
        var r = await second.RunAsync(Request([new("Q1", "b", "keep it local")], text: "ignored on resume"), default);
        Assert.Equal(PlannerEnd.Planned, r.End);
        var opening = backend.Requests[0].Messages[1].Text;
        Assert.Contains("-> Option 1; note: keep it local", opening, StringComparison.Ordinal);
        Assert.Contains("Add report export.", opening, StringComparison.Ordinal);
        Assert.DoesNotContain(backend.Requests[0].Tools, t => t.Name == AskQuestionsTool.ToolName);
    }

    [Fact]
    public async Task RunAsync_QuestionsThenAnswersThenPlan_RaisesNeedsYouClearedAndTheDraft_M303()
    {
        var events = new List<Kodemancer.Core.Delivery.Events.DeliveryEvent>();
        var listener = new ListEvents(events);
        PlannerSession With(params ScriptedTurn[] turns)
        {
            var model = new ResolvedModel(Tier.Deep, "deep", "planner-model", null, ProtocolFamily.ChatCompletions, "lab", new FakeModelBackend(turns));
            return new PlannerSession(_ => model, new PlannerOptions { Events = listener });
        }

        await With(Call("ask_questions", new { questions = new[] { PlanQuestionsTests.Question() } }), ScriptedTurn.FromText("Asked.")).RunAsync(Request(), default);
        Assert.Equal(PlannerPhase.AwaitingAnswers, State()!.Phase);
        var raised = Assert.IsType<Kodemancer.Core.Delivery.Events.NeedsYouRaised>(events[^1]);
        Assert.Equal((null, NeedsYouKind.Question, "questions"), (raised.TaskId, raised.Kind, raised.Code));
        Assert.All(events.SkipLast(1), e => Assert.Equal("planner-model", Assert.IsType<Kodemancer.Core.Delivery.Events.SpendAppended>(e).Model));
        events.Clear();

        var r = await With(WritePlan(WritePlanToolTests.Task()), Done()).RunAsync(Request([new("Q1", "b")]), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.IsType<Kodemancer.Core.Delivery.Events.NeedsYouCleared>(events[0]);
        Assert.Equal(SpecStatus.Draft, Assert.IsType<Kodemancer.Core.Delivery.Events.SpecStatusChanged>(events[^1]).Status);
        Assert.Contains("status: DRAFT", File.ReadAllText(new DeliveryPaths(_ws.Root).SpecFile("S1")), StringComparison.OrdinalIgnoreCase); // what a reload sees
        Assert.Equal(2, events.OfType<Kodemancer.Core.Delivery.Events.SpendAppended>().Count());
    }

    private sealed class ListEvents(List<Kodemancer.Core.Delivery.Events.DeliveryEvent> into) : Kodemancer.Core.Delivery.Events.IDeliveryEvents
    {
        public void Publish(Kodemancer.Core.Delivery.Events.DeliveryEvent e) => into.Add(e);
    }

    [Fact]
    public async Task RunAsync_Decide_TakesTheRecommendedOptions_RPL033()
    {
        var (first, _) = Session(Call("ask_questions", new { questions = new[] { PlanQuestionsTests.Question(options: 3, recommended: "c") } }), Done());
        await first.RunAsync(Request(), default);
        var (second, backend) = Session(WritePlan(WritePlanToolTests.Task()), Done());
        await second.RunAsync(Request(decide: true), default);

        Assert.Equal("c", Assert.Single(State()!.Answers).OptionId);
        Assert.Contains("-> Option 2 (recommended)", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_QuestionsAndPlanInOneTurn_QuestionsWin_RPL033()
    {
        var (session, _) = Session(WritePlan(WritePlanToolTests.Task()), Call("ask_questions", new { questions = new[] { PlanQuestionsTests.Question() } }), Done());
        Assert.Equal(PlannerEnd.NeedsYou, (await session.RunAsync(Request(), default)).End);
    }

    [Fact]
    public async Task RunAsync_CheckErrors_OneInTurnCorrectionThenPlanned_RPL030()
    {
        var cycle = new[] { WritePlanToolTests.Task("T01", "[T02]"), WritePlanToolTests.Task("T02", "[T01]") };
        var (session, backend) = Session(WritePlan(cycle), Done(), WritePlan(WritePlanToolTests.Task()), Done());
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        var correction = backend.Requests[2].Messages[^1].Text;
        Assert.Contains(PlanCodes.DependencyCycle, correction, StringComparison.Ordinal);
        Assert.Equal(["T01.md"], Directory.GetFiles(_ws.PathOf(".kodemancer/specs/S1/tasks")).Select(Path.GetFileName));
        Assert.Equal(2, State()!.Turns);
    }

    [Fact]
    public async Task RunAsync_ErrorsAfterTheCorrectionAndTheRetry_PlanHasErrorsWithoutAThirdCorrection_RPL030()
    {
        var (session, backend) = Session(Done(), Done(), Done(), Done());
        var r = await session.RunAsync(Request(), default);

        // RPL-030's correction plus M3-36's one automatic retry, then the person is told.
        Assert.Equal(PlannerEnd.PlanHasErrors, r.End);
        Assert.Equal(PlannerCodes.PlanMissing, Assert.Single(r.Errors).Code);
        Assert.Equal(3, backend.TurnsPlayed);
        Assert.Equal(PlannerPhase.Planning, State()!.Phase);
    }

    [Fact]
    public async Task RunAsync_ErrorsAfterTheCorrection_RetriedOnceAloneThenPlanned_M3_36()
    {
        var cycle = new[] { WritePlanToolTests.Task("T01", "[T02]"), WritePlanToolTests.Task("T02", "[T01]") };
        var (session, backend) = Session(WritePlan(cycle), Done(), WritePlan(cycle), Done(), WritePlan(WritePlanToolTests.Task()), Done());
        var r = await session.RunAsync(Request(), default);

        // M3-36: the person never sees the problems the automatic retry fixed.
        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Empty(r.Errors);
        Assert.Contains(PlanCodes.DependencyCycle, backend.Requests[4].Messages[^1].Text, StringComparison.Ordinal);
        Assert.Equal(3, State()!.Turns);
    }

    [Fact]
    public async Task RunAsync_AgainAfterPlanHasErrors_SnapshotListsTheErrorsAndAFreshCorrectionIsAllowed_RPL030()
    {
        var cycle = new[] { WritePlanToolTests.Task("T01", "[T02]"), WritePlanToolTests.Task("T02", "[T01]") };
        var (first, _) = Session(WritePlan(cycle), Done(), Done(), Done());
        Assert.Equal(PlannerEnd.PlanHasErrors, (await first.RunAsync(Request(), default)).End);

        var (second, backend) = Session(Done(), WritePlan(WritePlanToolTests.Task()), Done());
        var r = await second.RunAsync(Request(), default);

        Assert.Contains("fails the app's plan check:\n  - " + PlanCodes.DependencyCycle, backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Equal(PlannerEnd.Planned, r.End);
    }

    [Fact]
    public async Task RunAsync_OnlyWarnings_PlannedInOneLoopWithTheWarningsInTheReport_RPL031()
    {
        var uncovered = WritePlanToolTests.Task().Replace("covers: [G1]", "covers: []", StringComparison.Ordinal);
        var (session, backend) = Session(WritePlan(uncovered), Done());
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Equal(PlanCodes.Uncovered, Assert.Single(r.Report!.Warnings).Code);
        Assert.Equal(2, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_StoppedAfterWritePlan_ResumeShowsTheDraftInTheSnapshot_RPL036()
    {
        var (first, _) = Session(WritePlan(WritePlanToolTests.Task()), ScriptedTurn.FromError(new ProviderError.InvalidConfig("down")));
        Assert.Equal(PlannerEnd.Failed, (await first.RunAsync(Request(), default)).End);

        var (second, backend) = Session(Done());
        var r = await second.RunAsync(Request(), default);

        Assert.Contains("Draft of this spec: spec.md written; tasks: T01", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Equal(PlannerEnd.Planned, r.End);
    }

    [Fact]
    public async Task RunAsync_OtherSpecStatus_ComesFromDeliveryState_RPL036()
    {
        var paths = new DeliveryPaths(_ws.Root);
        Assert.True(new StateStore(paths).Save(new SpecState { SpecId = "S0", Status = SpecStatus.Completed }, null).IsSuccess);
        _ws.Write(".kodemancer/specs/S0/spec.md", WritePlanToolTests.Spec("S0"));
        var (session, backend) = Session(WritePlan(WritePlanToolTests.Task()), Done());
        await session.RunAsync(Request(), default);

        Assert.Contains("Specs in this repository: S0 (COMPLETED)", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_HandWrittenSpecFolder_RefusedBeforeAnyCall()
    {
        _ws.Write(".kodemancer/specs/S1/tasks/T01.md", WritePlanToolTests.Task());
        var (session, backend) = Session();
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(ApprovalCodes.SpecFolderExists, r.Code);
        Assert.Equal(0, backend.TurnsPlayed);
        Assert.True(File.Exists(_ws.PathOf(".kodemancer/specs/S1/tasks/T01.md")));
    }

    [Fact]
    public async Task RunAsync_ResumeAfterAPlannedRun_RechecksWithoutAModelCall_RPL036()
    {
        var (first, _) = Session(WritePlan(WritePlanToolTests.Task()), Done());
        await first.RunAsync(Request(), default);
        var (second, backend) = Session();
        var r = await second.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_NewRequestWhileQuestionsPending_SaysSoWithoutAModelCall_M325()
    {
        var (first, _) = Session(Call("ask_questions", new { questions = new[] { PlanQuestionsTests.Question() } }), ScriptedTurn.FromText("Asked."));
        await first.RunAsync(Request(), default);

        var (again, idle) = Session();
        var r = await again.RunAsync(Request(text: "Something else entirely."), default);

        Assert.Equal(PlannerEnd.NeedsYou, r.End);
        Assert.Equal(PlannerCodes.PendingQuestions, r.Code);
        Assert.Equal("Q1", Assert.Single(r.Questions).Id);
        Assert.Contains("1 pending question", r.Detail, StringComparison.Ordinal);
        Assert.Equal(0, idle.TurnsPlayed);
        Assert.Equal("Add report export.", State()!.Request);
    }

    [Fact]
    public async Task RunAsync_RestartWhileQuestionsPending_DiscardsStateAndDraftAndPlansTheNewRequest_M325()
    {
        var (first, _) = Session(Call("ask_questions", new { questions = new[] { PlanQuestionsTests.Question() } }), WritePlan(WritePlanToolTests.Task()), Done());
        await first.RunAsync(Request(), default);
        Assert.Equal(PlannerPhase.AwaitingAnswers, State()!.Phase);

        var (second, backend) = Session(WritePlan(WritePlanToolTests.Task()), Done());
        var r = await second.RunAsync(Request(text: "Export as CSV instead.") with { Restart = true }, default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Equal("Export as CSV instead.", State()!.Request);
        Assert.Empty(State()!.Questions);
        Assert.Contains("Export as CSV instead.", backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_RestartOnAnApprovedSpec_RefusedWithItsCode_M325()
    {
        var paths = new DeliveryPaths(_ws.Root);
        Assert.True(new StateStore(paths).Save(new SpecState { SpecId = "S1", Status = SpecStatus.InProgress }, null).IsSuccess);
        var (session, backend) = Session();
        var r = await session.RunAsync(Request() with { Restart = true }, default);

        Assert.Equal(PlannerCodes.RestartApproved, r.Code);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    public static TheoryData<string, string?, bool, string> RestartMisuse => new()
    {
        { "no request", "", false, PlannerCodes.RestartNeedsRequest },
        { "blank request", "   ", false, PlannerCodes.RestartNeedsRequest },
        { "with --answer", "Export as CSV instead.", false, PlannerCodes.RestartWithAnswer },
        { "with --decide", "Export as CSV instead.", true, PlannerCodes.RestartWithAnswer },
    };

    [Theory]
    [MemberData(nameof(RestartMisuse))]
    public async Task RunAsync_RestartMisuse_RefusedBeforeAnythingIsDiscarded_M325F02(string why, string? text, bool decide, string code)
    {
        var (first, _) = Session(Call("ask_questions", new { questions = new[] { PlanQuestionsTests.Question() } }), ScriptedTurn.FromText("Asked."));
        await first.RunAsync(Request(), default);
        var paths = new DeliveryPaths(_ws.Root);
        var stateBefore = File.ReadAllText(paths.PlannerFile("S1"));
        Directory.CreateDirectory(paths.SpecDir("S1"));
        var marker = Path.Combine(paths.SpecDir("S1"), "spec.md");
        File.WriteAllText(marker, "the user's own edit");
        IReadOnlyList<PlanAnswer>? answers = why == "with --answer" ? [new PlanAnswer("Q1", "a")] : null;

        var (session, backend) = Session(WritePlan(WritePlanToolTests.Task()), Done());
        var r = await session.RunAsync(Request(answers, decide, text!) with { Restart = true }, default);

        Assert.Equal(PlannerEnd.Failed, r.End);
        Assert.Equal(code, r.Code);
        Assert.Equal(0, backend.TurnsPlayed);
        Assert.Equal(stateBefore, File.ReadAllText(paths.PlannerFile("S1")));
        Assert.Equal("the user's own edit", File.ReadAllText(marker));
        Assert.Equal(PlannerPhase.AwaitingAnswers, State()!.Phase);
    }

    [Fact]
    public async Task RunAsync_SpecAlreadyInDelivery_RefusedBeforeAnyCall_RPL002()
    {
        var paths = new DeliveryPaths(_ws.Root);
        Assert.True(new StateStore(paths).Save(new SpecState { SpecId = "S1", Status = SpecStatus.InProgress }, null).IsSuccess);
        var (session, backend) = Session();
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerCodes.SpecInDelivery, r.Code);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_SecretInTheRequest_IsRedactedBeforeTheModelAndTheStateFile_DLV048()
    {
        var key = "sk-" + "test" + new string('k', 24);
        var (session, backend) = Session(WritePlan(WritePlanToolTests.Task()), Done());
        await session.RunAsync(Request(text: "use key " + key), default);

        Assert.DoesNotContain(key, backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(key, File.ReadAllText(new DeliveryPaths(_ws.Root).PlannerFile("S1")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_ProviderFails_FailedAndTheTurnIsSaved()
    {
        var (session, _) = Session(ScriptedTurn.FromError(new ProviderError.InvalidConfig("down")));
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Failed, r.End);
        Assert.Equal(PlannerCodes.PlannerStopped, r.Code);
        Assert.Equal(1, State()!.Turns);
    }
}

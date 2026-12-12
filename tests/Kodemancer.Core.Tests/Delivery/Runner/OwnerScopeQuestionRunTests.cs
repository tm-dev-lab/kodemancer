using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-22l (owner's second run): the builder asked for write access to a file outside its scope and the run waited. In Autonomous the
/// brief says such a write goes ahead (the reviewer judges it), and a question that still comes is answered by the app; Guided asks.
/// </summary>
public sealed class OwnerScopeQuestionRunTests : IDisposable
{
    private const string OwnerQuestion = "Task T04 needs ConflictError defined in src/petshop/errors.py, which is outside this task's scope ... "
        + "Grant write access to src/petshop/errors.py ...?";

    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    private static readonly TaskDocument Narrow = RunnerFixture.Doc("T1") with { Scope = ["src/**"] };

    private readonly RunnerFixture _fx = new();

    public OwnerScopeQuestionRunTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    private static ExecutorOutcome Asked(IReadOnlyList<string> options) => new(ExecutorEnd.NeedsYou, "question")
    {
        NeedsYou = NeedsYouKind.Question,
        Detail = OwnerQuestion, // as ExecutorSession ends a session on a question
        Result = RunnerFixture.Result() with { Question = new ExecutorQuestion(OwnerQuestion, options) },
    };

    private Task<RunReport> Run(AutonomyMode mode) =>
        _fx.Runner(new RunnerOptions { Mode = mode, Clock = () => Now }).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(Narrow)], CancellationToken.None);

    [Fact]
    public async Task Run_AutonomousOwnerScopeQuestion_BriefSaysOutsideWritesGoAheadAndTheAppAnswers()
    {
        _fx.Executor.Script.Enqueue(_ => Asked([]));

        var report = await Run(AutonomyMode.Autonomous);

        Assert.True(_fx.Executor.Calls[0].Request.Brief.Autonomous); // the brief carries OutsideScopeAutonomous
        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Contains(CarefulAnswer.OutsideScopeGoesAhead, _fx.Executor.Calls[1].Request.Brief.Note, StringComparison.Ordinal);
        var t = _fx.TaskState("T1");
        Assert.Empty(t.NeedsYou);
        Assert.Equal((DecisionKind.QuestionAnswered, AutonomyCodes.NoOptions), (t.DecidedAlone[0].Kind, t.DecidedAlone[0].Reason));
        Assert.Equal(OwnerQuestion, t.DecidedAlone[0].Details[0]);
    }

    [Fact]
    public async Task Run_AutonomousOwnerScopeQuestionWithOptions_FirstInReachOptionTaken()
    {
        _fx.Executor.Script.Enqueue(_ => Asked(["Grant write access to src/petshop/errors.py", "Define ConflictError inside the task's files"]));

        var report = await Run(AutonomyMode.Autonomous);

        Assert.Equal(RunEnd.Completed, report.End);
        Assert.Contains("the most careful option: Grant write access to src/petshop/errors.py", _fx.Executor.Calls[1].Request.Brief.Note, StringComparison.Ordinal);
        Assert.Empty(_fx.TaskState("T1").NeedsYou);
    }

    [Fact]
    public async Task Run_GuidedOwnerScopeQuestion_WaitsForThePerson()
    {
        _fx.Executor.Script.Enqueue(_ => Asked([]));

        var report = await Run(AutonomyMode.Guided);

        Assert.False(_fx.Executor.Calls[0].Request.Brief.Autonomous);
        Assert.Equal((RunEnd.NeedsYou, "question"), (report.End, report.Code));
        Assert.Equal("question: " + OwnerQuestion, Assert.Single(_fx.TaskState("T1").NeedsYou).Detail);
    }
}

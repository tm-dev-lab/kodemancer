using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Shell;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-22j: the live sessions from a hosted run's events.</summary>
public sealed class LiveWorkTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);

    private static SessionStarted Started(SessionRole role = SessionRole.Builder) =>
        new("012", "T03", role, 1, Now) { Model = "m", ModelName = "M 1", Effort = Effort.Low, Skills = ["Rust"] };

    private static SessionStep Step(StepKind kind, int seconds, SessionRole role = SessionRole.Builder, int? proof = null) =>
        new("012", "T03", role, kind, Now.AddSeconds(seconds)) { ProofIndex = proof };

    [Fact]
    public void Apply_SessionStarted_StartsWithItsStartStep()
    {
        var work = new LiveWork();

        Assert.True(work.Apply(Started()));

        var s = work.For("012", "T03")!;
        Assert.Equal((WorkingRole.Builder, "M 1", Effort.Low), (s.Role, s.ModelName, s.Effort));
        Assert.Equal(["Rust"], s.Skills);
        Assert.True(s.Current!.IsStart);
        Assert.Null(work.For("012", "T04"));
    }

    [Fact]
    public void Apply_SameStepAgain_IsOneStep_KeepsItsStart()
    {
        var work = new LiveWork();
        work.Apply(Started());
        work.Apply(Step(StepKind.Read, 1));

        Assert.False(work.Apply(Step(StepKind.Read, 5)));
        Assert.Equal(Now.AddSeconds(1), work.For("012", "T03")!.Current!.At);
        Assert.True(work.Apply(Step(StepKind.RunProof, 6, proof: 0)));
        Assert.True(work.Apply(Step(StepKind.RunProof, 7, proof: 1)));
    }

    [Fact]
    public void Apply_ManySteps_KeepsTheLastEight_EarlierNewestFirst()
    {
        var work = new LiveWork();
        work.Apply(Started());
        for (var i = 0; i < 10; i++)
            work.Apply(Step(i % 2 == 0 ? StepKind.Read : StepKind.Change, i + 1));

        var s = work.For("012", "T03")!;
        Assert.Equal(8, s.Steps.Count);
        Assert.Equal([Now.AddSeconds(9), Now.AddSeconds(8), Now.AddSeconds(7)], s.Earlier(3).Select(e => e.At));
    }

    [Fact]
    public void Apply_StepOfAnotherRoleOrWithoutSession_IsIgnored()
    {
        var work = new LiveWork();
        Assert.False(work.Apply(Step(StepKind.Read, 1)));
        work.Apply(Started(SessionRole.Reviewer));

        Assert.False(work.Apply(Step(StepKind.Change, 2)));
        Assert.True(work.Apply(Step(StepKind.ReadChanges, 3, SessionRole.Reviewer)));
        Assert.Equal(WorkingRole.Reviewer, work.For("012", "T03")!.Role);
    }

    [Fact]
    public void Apply_ProofEntryStarted_StartsTestingAtTheClock_NextEntryContinues()
    {
        var time = new ManualTimeProvider(Now);
        var work = new LiveWork(time);
        work.Apply(Started());

        Assert.True(work.Apply(new ProofEntryStarted("012", "T03", 0, false)));
        time.Advance(TimeSpan.FromSeconds(4));
        work.Apply(new ProofEntryStarted("012", "T03", 1, false));

        var s = work.For("012", "T03")!;
        Assert.Equal((WorkingRole.Testing, Now), (s.Role, s.StartedAt));
        Assert.Equal((1, Now.AddSeconds(4)), (s.Current!.ProofIndex, s.Current.At));
        Assert.False(work.Apply(new ProofEntryStarted("012", null, 0, false))); // the final check's proof: no task
    }

    [Fact]
    public void Apply_Integrated_ForgetsTheTask_ClearForgetsAll()
    {
        var work = new LiveWork();
        work.Apply(Started());

        Assert.True(work.Apply(new Integrated("012", "T03", "abc")));
        Assert.Null(work.For("012", "T03"));
        work.Apply(Started());
        work.Clear();
        Assert.Null(work.For("012", "T03"));
    }
}

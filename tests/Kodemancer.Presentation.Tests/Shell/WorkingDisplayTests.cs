using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Models;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-22j (gap5/BoardWhoIsWorking, BoardWhoIsWorkingFlyout, WhoIsWorkingNarrow): who is working on a card, as words.</summary>
public sealed class WorkingDisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);

    private static TaskCard Card(TaskPhase? phase = TaskPhase.Executing) =>
        new("T04", "Checkout with an order number", BoardColumn.Building, CardBadge.None, DeliveryTaskStatus.InProgress,
            phase, 1, 0, TaskTier.Normal, "gpt-5", 0.31m, null, null, null)
        {
            Number = 4, ProofName = "the checkout test", AttemptStartedAt = Now.AddSeconds(-192), LogFolder = "/logs/012/T04",
        };

    private static LiveSession Builder(params LiveStep[] steps) =>
        new(WorkingRole.Builder, 1, Now.AddSeconds(-192), [new LiveStep(StepKind.Other, null, Now.AddSeconds(-192)) { IsStart = true }, .. steps])
        {
            Model = "claude-haiku-5-5", ModelName = "Haiku 5.5", Effort = Effort.High, Tier = Tier.Standard, Skills = ["TypeScript"],
        };

    private static WorkingBlock Block(TaskCard card, LiveSession? live, bool unpriced = false) =>
        WorkingDisplay.For(card, live, "$0.31", unpriced, Now, TimeZoneInfo.Utc)!;

    [Theory]
    [InlineData(260, WorkingForm.Wide)]
    [InlineData(200, WorkingForm.Wide)]
    [InlineData(199, WorkingForm.Default)]
    [InlineData(140, WorkingForm.Default)]
    [InlineData(139, WorkingForm.Narrow)]
    [InlineData(110, WorkingForm.Narrow)]
    [InlineData(109, WorkingForm.Smallest)]
    public void FormFor_MeasuredWidth_PicksTheForm(double width, WorkingForm form) => Assert.Equal(form, WorkingBlock.FormFor(width));

    [Fact]
    public void Compact_UnderOneFortyPixels_IsTrue() => Assert.Equal((true, false), (WorkingBlock.Compact(139), WorkingBlock.Compact(140)));

    [Fact]
    public void For_BuilderWithSteps_LinesPerForm_AsDrawn()
    {
        var block = Block(Card(), Builder(new LiveStep(StepKind.Read, null, Now.AddSeconds(-120)), new LiveStep(StepKind.RunProof, 0, Now.AddSeconds(-6))));

        Assert.Equal(new WorkingLines("Building", " · Haiku 5.5", "high effort · TypeScript", true, "Running the checkout test"), block.Lines(WorkingForm.Wide));
        Assert.Equal(new WorkingLines("Building", null, "Haiku 5.5 · high", false, "Running the checkout test"), block.Lines(WorkingForm.Default));
        Assert.Equal(new WorkingLines("Building", null, "Haiku 5.5", false, null), block.Lines(WorkingForm.Narrow));
        Assert.Equal(new WorkingLines("Building", null, null, false, null), block.Lines(WorkingForm.Smallest));
        Assert.Equal("Building · Haiku 5.5", block.Tooltip);
    }

    [Fact]
    public void For_Builder_NarratorNameIsWhole_OnEveryForm()
    {
        var block = Block(Card(), Builder(new LiveStep(StepKind.RunProof, 0, Now.AddSeconds(-6))));

        Assert.Equal("Building with Haiku 5.5, high effort. Running the checkout test. Show who is working", block.Name);
    }

    [Fact]
    public void For_Builder_FlyoutRowsAndEarlierSteps()
    {
        var block = Block(Card(), Builder(new LiveStep(StepKind.Read, null, Now.AddSeconds(-120)), new LiveStep(StepKind.Change, null, Now.AddSeconds(-60)),
            new LiveStep(StepKind.RunProof, 0, Now.AddSeconds(-6))));

        Assert.Equal("Building now", block.FlyoutTitle);
        Assert.Equal("Task 4 · Checkout with an order number", block.Task);
        Assert.Equal("for 6 s", block.StepFor);
        Assert.Equal("Running the checkout test, for 6 s", block.StepName);
        Assert.Equal(["14:04 Changed the code", "14:03 Read the code", "14:01 Started from the task and its proof"], block.Earlier.Select(e => e.Name));
        Assert.Equal(
        [
            "Who · The builder · writes the code and its tests, then hands them to the reviewer",
            "Extra know-how · TypeScript",
            "Model · Haiku 5.5 · high effort · Standard kind of work",
            "Try · First try · started 14:01 · 3 min 12 s so far",
            "Spent so far · $0.31 · on this task",
        ], block.Rows.Select(r => r.Name));
        Assert.Equal("/logs/012/T04", block.LogFolder);
    }

    [Fact]
    public void For_UnpricedModel_SaysSoUnderTheSpend() =>
        Assert.Equal(BoardText.NoPriceForModel, Block(Card(), Builder(), unpriced: true).Rows[^1].Sub);

    [Fact]
    public void For_NoLiveEvents_BuilderFromTheState_WorkingOnTheCode()
    {
        var block = Block(Card() with { Effort = null }, null);

        Assert.Equal("Working on the code", block.Step);
        Assert.Null(block.StepFor);
        Assert.False(block.HasEarlier);
        Assert.Equal("gpt-5", block.Model);
        Assert.Null(block.Effort); // an unset effort is never shown as "default"
        Assert.DoesNotContain(block.Rows, r => r.Label == ConversationText.ExtraKnowHow);
        Assert.Equal("Building with gpt-5. Working on the code. Show who is working", block.Name);
    }

    [Fact]
    public void For_OtherStep_ReadsWorkingOnTheCode() =>
        Assert.Equal("Working on the code", Block(Card(), Builder(new LiveStep(StepKind.Other, null, Now))).Step);

    [Fact]
    public void For_Testing_RunByKodemancer_NoModelRow()
    {
        var live = new LiveSession(WorkingRole.Testing, 0, Now.AddSeconds(-4), [new LiveStep(StepKind.RunProof, 0, Now.AddSeconds(-4))]);
        var block = Block(Card(TaskPhase.Proving), live);

        Assert.Equal(new WorkingLines("Testing", null, "run by Kodemancer", false, "Running the checkout test"), block.Lines(WorkingForm.Default));
        Assert.Equal("Testing · run by Kodemancer", block.Tooltip);
        Assert.Equal("Testing, run by Kodemancer. Running the checkout test. Show who is working", block.Name);
        Assert.DoesNotContain(block.Rows, r => r.Label == BoardText.ModelLabel);
        Assert.Equal(BoardText.KodemancerItself, block.Rows[0].Value);
    }

    /// <summary>Review F-01: Proving starts before the proof runs (the setup may reinstall packages): no event, no "Running".</summary>
    [Fact]
    public void For_TestingWithoutEvents_WorkingOnTheCode()
    {
        var block = Block(Card(TaskPhase.Proving), null);

        Assert.Equal("Working on the code", block.Step);
        Assert.Null(block.StepFor);
        Assert.Equal("Testing, run by Kodemancer. Working on the code. Show who is working", block.Name);
    }

    /// <summary>Review N3: a session of an earlier try (a run the command line resumed raises no events) is never shown.</summary>
    [Fact]
    public void For_LiveSessionOfAnotherTry_IsIgnored()
    {
        var block = Block(Card() with { Attempt = 2 }, Builder(new LiveStep(StepKind.Change, null, Now)));

        Assert.Equal("Working on the code", block.Step);
        Assert.Equal("gpt-5", block.Model);
    }

    [Fact]
    public void For_ReviewerWithoutEvents_NoBuilderModelShown()
    {
        var block = Block(Card(TaskPhase.Reviewing), null);

        Assert.Equal("Reviewing", block.RoleWord);
        Assert.Null(block.Model);
        Assert.Equal("Working on the code", block.Step);
        Assert.Equal(BoardText.TheReviewer, block.Rows[0].Value);
    }

    [Fact]
    public void For_LiveSessionOfAnotherRole_IsIgnored()
    {
        var block = Block(Card(TaskPhase.Reviewing), Builder(new LiveStep(StepKind.Change, null, Now)));

        Assert.Null(block.Model);
        Assert.Equal("Working on the code", block.Step);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(TaskPhase.Integrating)]
    public void For_NoWorkingPhase_IsNull(TaskPhase? phase) =>
        Assert.Null(WorkingDisplay.For(Card(phase), null, null, false, Now));

    [Theory]
    [InlineData(6, "6 s")]
    [InlineData(192, "3 min 12 s")]
    [InlineData(3840, "1 h 4 min")]
    [InlineData(-5, "0 s")]
    public void Duration_WholeSeconds(int seconds, string words) => Assert.Equal(words, BoardText.Duration(TimeSpan.FromSeconds(seconds)));
}

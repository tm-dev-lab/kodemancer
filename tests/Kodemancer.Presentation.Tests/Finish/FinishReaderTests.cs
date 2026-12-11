using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>M3-13: a feature's end read from the fixtures: Git for delivered (principle 3), the saved check and hand-off from the state.</summary>
public sealed class FinishReaderTests
{
    internal static FinishFacts Facts(FixtureRepo repo, string specId = "012", decimal? cap = 15.00m)
    {
        var read = FinishReader.Read(repo.Root, specId, new RunCap(cap, false));
        Assert.True(read.IsSuccess, read.IsSuccess ? "" : read.Error.ToString());
        return read.Value;
    }

    [Fact]
    public void Read_EveryTaskDelivered_IsAtTheFinalCheck_WithTheEnginesProofList()
    {
        using var repo = AppFixtures.Final();

        var facts = Facts(repo);

        Assert.True(facts.AtFinalCheck);
        Assert.Null(facts.Final);
        Assert.Equal(5, facts.DeliveredCount);
        Assert.Equal(facts.Tasks.SelectMany(t => t.Proof).Distinct(StringComparer.Ordinal), facts.Proof);
        Assert.Equal(["G1", "G2", "G3"], facts.Goals.Select(g => g.Ref));
        Assert.NotNull(facts.Usd);
        Assert.Equal(15.00m, facts.CapUsd);
    }

    [Fact]
    public void Read_NotEveryTaskDelivered_IsNotAtTheFinalCheck()
    {
        using var repo = AppFixtures.Review();

        var facts = Facts(repo);

        Assert.False(facts.AtFinalCheck);
        Assert.Equal(3, facts.DeliveredCount);
    }

    [Fact]
    public void Read_Completed_HasTheSavedCheckAndHandoff()
    {
        using var repo = AppFixtures.FinalMet();

        var facts = Facts(repo);

        Assert.True(facts.IsCompleted);
        Assert.Equal(FinalVerificationStatus.Passed, facts.Final!.Status);
        Assert.Equal(6, facts.Final.Proofs.Count);
        Assert.Equal(HandoffCodes.AdvancedCheckout, facts.Handoff!.Code);
        Assert.Equal("9a1c2e3f4b5d6a7b8c9d0e1f2a3b4c5d6e7f8a9b", facts.BaseSha);
        Assert.Equal(["There is no test for an account with no invoices."], facts.Observations);
        Assert.Equal(1, facts.Retried);
    }

    [Fact]
    public void Read_FixConfirmed_TheFixTaskJoinsLast()
    {
        using var repo = AppFixtures.FinalFix();

        var facts = Facts(repo);

        var fix = Assert.IsType<FinishTask>(facts.FixTask);
        Assert.Equal(("T06", 6, FinishText.FixTaskTitle, false), (fix.TaskId, fix.Number, fix.Title, fix.IsDelivered));
        Assert.Equal(5, facts.Planned.Count);
        Assert.True(facts.AtFinalCheck);
    }

    [Fact]
    public void Read_FixProposed_TheFixTaskIsNotInTheFeatureYet()
    {
        using var repo = AppFixtures.FinalFixProposed();

        var facts = Facts(repo);

        Assert.Null(facts.FixTask);
        Assert.Equal(5, facts.Tasks.Count);
        Assert.Equal(FinalVerificationStatus.FixProposed, facts.Final!.Status);
    }

    [Fact]
    public void Read_ModelWithoutPrice_IsNamed_M3_27()
    {
        using var repo = AppFixtures.Final("invoicer-final-met", "invoicer-unpriced");

        var facts = Facts(repo);

        Assert.Equal([new UnpricedModel("openai", "gpt-5")], facts.Unpriced);
    }

    [Fact]
    public void Read_InvalidId_IsCodedNotThrown()
    {
        using var repo = AppFixtures.Final();

        var read = FinishReader.Read(repo.Root, "../x", new RunCap(null, false));

        Assert.False(read.IsSuccess);
        Assert.Equal(FinishCodes.FeatureUnreadable, read.Error.Code);
    }

    [Fact]
    public void Read_MissingFeature_IsCoded()
    {
        using var repo = AppFixtures.Final();

        var read = FinishReader.Read(repo.Root, "099", new RunCap(null, false));

        Assert.False(read.IsSuccess);
        Assert.Equal(FinishCodes.FeatureUnreadable, read.Error.Code);
    }

    [Fact]
    public void Snapshot_LastDelivered_IsTheCompletedFeature()
    {
        using var repo = AppFixtures.FinalMet();

        var snapshot = AppFixtures.Read(repo);

        var last = Assert.IsType<DeliveredFeature>(snapshot.LastDelivered);
        Assert.Equal(("012", "Export invoices as CSV", 5), (last.SpecId, last.Title, last.Tasks));
        Assert.True(last.Handoff!.IsDelivered);
    }
}

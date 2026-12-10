using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Tests.Board;

/// <summary>A corrupt or half-written file is a coded problem in place of what it would draw, never an exception.</summary>
public sealed class SnapshotProblemsTests
{
    [Fact]
    public void Read_HalfWrittenState_SpecIsAProblemAndTheRestDraws()
    {
        using var repo = AppFixtures.Live();
        var state = repo.PathOf(".kodemancer/state/012.json");
        var text = File.ReadAllText(state);
        File.WriteAllText(state, text[..(text.Length / 2)]);

        var snap = AppFixtures.Read(repo);

        Assert.Null(snap.Active);
        var problem = Assert.Single(snap.Problems);
        Assert.Equal(("012", state, DeliveryCodes.InvalidState), (problem.SpecId, problem.File, problem.Code));
        Assert.Equal(["011", "013"], snap.Queue.Select(q => q.SpecId));
        Assert.Single(snap.Ideas);
    }

    [Fact]
    public void Read_HalfWrittenSpec_IsCodedProblem()
    {
        using var repo = AppFixtures.Live();
        repo.Write(".kodemancer/specs/011/spec.md", "---\nid: \"011\"\ntitle: Rate-li");

        var snap = AppFixtures.Read(repo);

        Assert.Equal([("011", DeliveryCodes.UnterminatedFrontMatter)], snap.Problems.Select(p => (p.SpecId, p.Code)));
        Assert.Equal(["013"], snap.Queue.Select(q => q.SpecId));
        Assert.NotNull(snap.Active);
    }

    [Fact]
    public void Read_BrokenTaskFile_CardLeftOutAndReportedOnTheLane()
    {
        using var repo = AppFixtures.Live();
        repo.Write(".kodemancer/specs/012/tasks/T05.md", "---\nid: T05\ntitle: README section\ntier: normal\nproof: []\n---\n");

        var lane = AppFixtures.Read(repo).Active!;

        Assert.Equal(4, lane.Total);
        Assert.DoesNotContain(lane.Cards, c => c.TaskId == "T05");
        Assert.Contains(lane.Problems, p => p.File == "T05.md" && p.Code == DeliveryCodes.EmptyProof);
        Assert.Contains(lane.Problems, p => p.Code == PresentationCodes.UnknownTask);
    }

    [Fact]
    public void Read_SpendLineCutByACrash_IsSkippedAndCounted()
    {
        using var repo = AppFixtures.Live();
        File.AppendAllText(repo.PathOf(".kodemancer/state/012.spend.jsonl"), "{\"timestamp\":\"2026-12-10T13:50:00+00:00\",\"spec\":\"012\",\"ta");

        var spend = AppFixtures.Read(repo).Active!.Spend;

        Assert.Equal((4.68m, 1), (spend.Usd, spend.SkippedLines));
    }

    [Fact]
    public void Read_CorruptPlannerProgress_IsCodedProblem()
    {
        using var repo = AppFixtures.Live();
        repo.Write(".kodemancer/state/013.planner.json", "{ \"version\": 1, ");

        var snap = AppFixtures.Read(repo);

        Assert.Equal([("013", DeliveryCodes.InvalidState)], snap.Problems.Select(p => (p.SpecId, p.Code)));
        Assert.Equal(["011"], snap.Queue.Select(q => q.SpecId));
    }

    [Fact]
    public void Read_EmptySpecFolder_IsNoSpecProblem()
    {
        using var repo = AppFixtures.Live();
        Directory.CreateDirectory(repo.PathOf(".kodemancer/specs/015"));

        var snap = AppFixtures.Read(repo);

        Assert.Equal([("015", PresentationCodes.NoSpec)], snap.Problems.Select(p => (p.SpecId, p.Code)));
    }

    [Fact]
    public void Read_InvalidSpecFolderName_IsIgnored()
    {
        using var repo = AppFixtures.Live();
        Directory.CreateDirectory(repo.PathOf(".kodemancer/specs/not valid"));

        Assert.Empty(AppFixtures.Read(repo).Problems);
    }
}

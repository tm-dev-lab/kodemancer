using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-06: the lane is updated in place, so a card keeps its identity across reloads and a column change is a move the
/// view can animate (premium bar 2; S10 "Card changes column").
/// </summary>
public sealed class LaneViewModelTests
{
    /// <summary>The live fixture after a CLI <c>deliver</c> moved T03 on to its proof (IN_REVIEW, PROVING: Testing).</summary>
    public static FixtureRepo Proving() => FixtureRepo.Build(
        FixtureRepo.SourcePath("tests/fixtures/app/invoicer"),
        FixtureRepo.SourcePath("tests/fixtures/app/invoicer-live"),
        FixtureRepo.SourcePath("tests/fixtures/app/invoicer-live-proving"));

    private static LaneDisplay Lane(FixtureRepo repo) => BoardDisplay.Lane(AppFixtures.Read(repo).Active!);

    [Fact]
    public void Apply_SameFeatureRead_KeepsEveryCardAndReportsTheMove()
    {
        using var live = AppFixtures.Live();
        using var proving = Proving();
        var lane = new LaneViewModel();
        lane.Apply(Lane(live));
        var before = lane.Cards.ToList();
        var raised = new List<CardMove>();
        lane.Moved += raised.AddRange;

        var moves = lane.Apply(Lane(proving));

        Assert.Equal(before, lane.Cards); // the same instances, in the same order
        Assert.Equal([new CardMove("T03", (int)BoardColumn.Building, (int)BoardColumn.Testing)], moves);
        Assert.Equal(moves, raised);
        Assert.Equal("Testing", ShellText.Columns[lane.Cards[2].Display.Column]);
        Assert.False(moves[0].ToDelivered);
    }

    [Fact]
    public void Apply_NothingMoved_RaisesNothing()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();
        lane.Apply(Lane(live));
        var raised = 0;
        lane.Moved += _ => raised++;

        Assert.Empty(lane.Apply(Lane(live)));
        Assert.Equal(0, raised);
    }

    [Fact]
    public void Apply_ReachesDelivered_IsAMoveToDelivered()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();
        var first = Lane(live);
        lane.Apply(first);
        var delivered = first with
        {
            Cards = first.Cards.Select(c => c.Key == "T03" ? c with { Column = (int)BoardColumn.Delivered, Size = CardSize.Compact } : c).ToList(),
        };

        var moves = lane.Apply(delivered);

        Assert.True(Assert.Single(moves).ToDelivered);
    }

    [Fact]
    public void Apply_AnotherFeature_StartsAFreshLaneWithoutMoves()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();
        var first = Lane(live);
        lane.Apply(first);
        var before = lane.Cards.ToList();

        var moves = lane.Apply(first with { SpecId = "099", Cards = first.Cards.Select(c => c with { Column = 0 }).ToList() });

        Assert.Empty(moves);
        Assert.DoesNotContain(lane.Cards, before.Contains);
    }

    [Fact]
    public void Apply_TaskAddedAndRemoved_KeepsTheOthers()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();
        var first = Lane(live);
        lane.Apply(first);
        var t01 = lane.Cards[0];
        var fix = first.Cards[4] with { Key = "T06", Order = 4, Title = "Add the missing currency column" };

        lane.Apply(first with { Cards = [.. first.Cards.Take(4), fix] });

        Assert.Equal(["T01", "T02", "T03", "T04", "T06"], lane.Cards.Select(c => c.Key));
        Assert.Same(t01, lane.Cards[0]);
    }

    /// <summary>F-01: every reload replaces the display record, but a read with the same figures changes none of them.</summary>
    [Fact]
    public void Apply_SameReadAgain_ReportsNoFigureChange()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();
        lane.Apply(Lane(live));
        var raised = new List<LaneFigures>();
        var displayRaised = 0;
        lane.FiguresChanged += raised.Add;
        lane.PropertyChanged += (_, e) => displayRaised += e.PropertyName == nameof(LaneViewModel.Display) ? 1 : 0;

        lane.Apply(Lane(live)); // a fresh read: a new record and a new card list, the same words

        Assert.Equal(1, displayRaised); // the reload still replaces the record...
        Assert.Empty(raised); // ...but no figure changed, so nothing fades or is announced
    }

    [Fact]
    public void Apply_OnlySpendAmountChanged_ReportsOnlyTheAmount()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();
        var first = Lane(live);
        lane.Apply(first);
        var raised = new List<LaneFigures>();
        lane.FiguresChanged += raised.Add;

        lane.Apply(Lane(live) with { Spent = "$5.10", SpendFraction = 0.34 });

        Assert.Equal([LaneFigures.SpendAmount], raised); // M3-09: below every notice threshold: drawn, not announced
        Assert.Equal("Spent $5.10 of the $15.00 spending limit", lane.Display.SpendName);
    }

    /// <summary>T03 goes on to its proof: the card moves, but "2 of 5 delivered", the running line and the spend stay.</summary>
    [Fact]
    public void Apply_CardMovedFiguresSame_ReportsTheMoveOnly()
    {
        using var live = AppFixtures.Live();
        using var proving = Proving();
        var lane = new LaneViewModel();
        lane.Apply(Lane(live));
        var raised = new List<LaneFigures>();
        lane.FiguresChanged += raised.Add;

        var moves = lane.Apply(Lane(proving));

        Assert.Single(moves);
        Assert.Empty(raised);
    }

    [Theory]
    [InlineData("Progress", LaneFigures.Progress)]
    [InlineData("Running", LaneFigures.Progress)]
    [InlineData("RunningTone", LaneFigures.Progress)]
    [InlineData("Spent", LaneFigures.SpendAmount)]
    [InlineData("Limit", LaneFigures.Spend)]
    [InlineData("SpendFraction", LaneFigures.SpendAmount)]
    [InlineData("SpendFraction80", LaneFigures.Spend)]
    [InlineData("SpendFraction80Autonomous", LaneFigures.SpendAmount)]
    [InlineData("Title", LaneFigures.None)]
    public void Compare_OneFieldChanged_NamesItsGroup(string field, LaneFigures expected)
    {
        using var live = AppFixtures.Live();
        var before = Lane(live);
        var after = field switch
        {
            "Progress" => before with { Progress = "3 of 5 delivered" },
            "Running" => before with { Running = "Working on: something else" },
            "RunningTone" => before with { RunningTone = RunningTone.Stopped },
            "Spent" => before with { Spent = "$9.99" },
            "Limit" => before with { Limit = null },
            "SpendFraction" => before with { SpendFraction = 0.5 },
            "SpendFraction80" => before with { SpendFraction = 0.85, Warn = true, Autonomous = false }, // Guided: no notice, the lane says it
            "SpendFraction80Autonomous" => before with { SpendFraction = 0.85, Warn = true, Autonomous = true }, // the notice says it (M3-24)
            _ => before with { Title = "Another title" },
        };

        Assert.Equal(expected, LaneViewModel.Compare(before, after));
    }

    [Fact]
    public void Apply_FirstReadOrAnotherFeature_ReportsNoFigureChange()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();
        var raised = new List<LaneFigures>();
        lane.FiguresChanged += raised.Add;
        var first = Lane(live);

        lane.Apply(first);
        lane.Apply(first with { SpecId = "099", Spent = "$0.00", Progress = "0 of 5 delivered" });

        Assert.Empty(raised);
    }

    [Fact]
    public void Apply_DuplicateTaskId_DoesNotThrowAndKeepsTheFirst()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();
        var first = Lane(live);
        var twice = first with { Cards = [.. first.Cards, first.Cards[0] with { Title = "A second T01" }] };

        lane.Apply(twice);
        lane.Apply(twice); // the second read is where a lane holding two T01 cards threw

        Assert.Equal(["T01", "T02", "T03", "T04", "T05"], lane.Cards.Select(c => c.Key));
        Assert.Equal(first.Cards[0].Title, lane.Cards[0].Display.Title);
    }

    [Fact]
    public void Apply_Null_ClearsTheLane()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();
        lane.Apply(Lane(live));

        lane.Apply(null);

        Assert.Equal((false, 0, string.Empty), (lane.HasLane, lane.Cards.Count, lane.Digest));
    }

    [Fact]
    public void Digest_NamesEachCardsColumn()
    {
        using var live = AppFixtures.Live();
        var lane = new LaneViewModel();

        lane.Apply(Lane(live));

        Assert.Equal("T01:Delivered,T02:Delivered,T03:Building,T04:Ready,T05:Ready", lane.Digest);
    }
}

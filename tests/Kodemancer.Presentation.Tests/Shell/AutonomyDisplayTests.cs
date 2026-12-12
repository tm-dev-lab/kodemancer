using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-24 UI part A: the "Decided alone · N" chip on task cards (gap2/AutonomousConsent inset) from the fixture layer
/// <c>invoicer-decided-alone</c>, read through the real state reader, and the consent dialog's words.
/// </summary>
public sealed class AutonomyDisplayTests
{
    private static TaskCard Card(int decided, BoardColumn column = BoardColumn.Reviewing, CardBadge badge = CardBadge.None) =>
        new("T04", "Add an Export button to the invoice list", column, badge, DeliveryTaskStatus.InReview, TaskPhase.Reviewing,
            1, 0, null, null, 0.88m, null, null, null)
        {
            DecidedAlone = decided,
            // M3-22d: the chip counts the rows of what was decided, so the card carries the decisions themselves.
            Decisions = [.. Enumerable.Range(0, decided).Select(i => Kodemancer.Core.Delivery.Autonomy.AloneDecision.Of(
                Kodemancer.Core.Delivery.Autonomy.DecisionKind.CommandDenied, "denied", DateTimeOffset.UnixEpoch.AddMinutes(i), ["rm -rf dist"]))],
        };

    [Fact]
    public void Read_DecidedAloneLayer_CountsTheEntriesPerTask()
    {
        using var repo = AppFixtures.DecidedAlone();

        var lane = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)).Active!;

        Assert.Equal([0, 0, 1, 2, 0], lane.Cards.Select(c => c.DecidedAlone));
        Assert.Equal([BoardColumn.Delivered, BoardColumn.Delivered, BoardColumn.Delivered, BoardColumn.Reviewing, BoardColumn.Ready],
            lane.Cards.Select(c => c.Column));
        Assert.Empty(lane.Problems);
        Assert.Equal(ConsentScopeOf(lane), Kodemancer.Hosting.Delivery.ConsentScope.Feature);
    }

    private static Kodemancer.Hosting.Delivery.ConsentScope? ConsentScopeOf(LaneView lane) => lane.Consent?.Scope;

    [Theory]
    [InlineData(null, 20.0, "$20.00")] // a feature consent of $20, no run cap: the run stops at $20
    [InlineData(15.0, 10.0, "$10.00")] // run cap $15, consent $10: the smaller
    [InlineData(15.0, null, "$15.00")] // a consent without a limit: the run's cap alone
    public void Lane_FeatureConsent_ShowsTheLimitTheRunWillUse_ReviewF02(double? runCap, double? limit, string shown)
    {
        using var repo = AppFixtures.Live();
        var paths = new DeliveryPaths(repo.Root);
        var consent = new Kodemancer.Hosting.Delivery.AutonomyConsent(Kodemancer.Hosting.Delivery.ConsentScope.Feature, "012", "Ana",
            DateTimeOffset.UnixEpoch, (decimal?)limit);
        Assert.True(Kodemancer.Hosting.Delivery.AutonomyConsents.Record(paths, consent).IsSuccess);

        var lane = AppFixtures.Read(repo, AppFixtures.Options((decimal?)runCap)).Active!;
        var display = BoardDisplay.Lane(lane);

        Assert.Equal(shown, display.Limit);
        Assert.Equal((double)(4.68m / decimal.Parse(shown[1..], System.Globalization.CultureInfo.InvariantCulture)), lane.Spend.Fraction!.Value, 6);
        Assert.Contains(shown, display.SpendName, StringComparison.Ordinal);
    }

    [Fact]
    public void Lane_DecidedAloneLayer_DrawsTheChipsAsTheInset()
    {
        using var repo = AppFixtures.DecidedAlone();

        var display = BoardDisplay.Lane(AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)).Active!);

        var t04 = display.Cards.Single(c => c.Key == "T04");
        Assert.Equal(("Decided alone · 2", "First try", "$0.88", CardSize.Full), (t04.DecidedAlone, t04.Footer, t04.Spend, t04.Size));
        Assert.StartsWith("Add an Export button to the invoice list · Reviewing · Decided alone 2 times · First try · $0.88", t04.AutomationName, StringComparison.Ordinal);
        Assert.Equal(2, t04.Decisions.Count);
        Assert.True(display.Autonomous);
    }

    [Fact]
    public void Card_NothingDecidedAlone_HasNoChip()
    {
        var card = BoardDisplay.Card(Card(0), 3);

        Assert.Null(card.DecidedAlone);
        Assert.Null(card.DecidedAloneName);
    }

    [Fact]
    public void Card_DeliveredWithDecisions_IsFullSoTheChipShows()
    {
        var card = BoardDisplay.Card(Card(1, BoardColumn.Delivered), 2);

        Assert.Equal((CardSize.Full, "Decided alone · 1"), (card.Size, card.DecidedAlone));
        Assert.StartsWith("Add an Export button to the invoice list · Delivered · Decided alone once", card.AutomationName, StringComparison.Ordinal);
    }

    [Fact]
    public void Card_ChipAndBadge_BothShow()
    {
        var card = BoardDisplay.Card(Card(3, badge: CardBadge.NeedsYou), 3);

        Assert.Equal((BoardText.WaitingForYou, "Decided alone · 3"), (card.Badge, card.DecidedAlone));
    }

    [Fact]
    public void Text_ToStop_NamesPauseAtTheTopOfTheWindow() =>
        Assert.Equal("To stop, press Pause at the top of the window or switch back to Guided. Work in progress is kept.",
            AutonomyText.ToStopLead + AutonomyText.ToStopRest);

    [Fact]
    public void Text_StillNeedsYou_IsTheFramesLine() =>
        Assert.Equal("It will still need you for a step that needs administrator rights, or a task still failing after its rewrite. "
                     + "That feature waits in Needs you; the next one in line starts.", AutonomyText.StillNeedsYouLead + AutonomyText.StillNeedsYouRest);

    [Fact]
    public void Text_Intro_NamesTheFeature() =>
        Assert.Equal("Export invoices as CSV will keep going without waiting for you. Every change is still tested and reviewed before it "
                     + "reaches your project, and each decision made alone is written down.", AutonomyText.Intro("Export invoices as CSV"));

    [Fact]
    public void Text_DialogWords_NeverSayDangerOrWarning()
    {
        // Owner: the tone is info and neutral, never red; plain words (principle 10).
        var words = typeof(AutonomyText).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);
        foreach (var text in words)
            Assert.DoesNotMatch(@"(?i)\b(danger|warning|risk|caution)\b", text);
    }
}

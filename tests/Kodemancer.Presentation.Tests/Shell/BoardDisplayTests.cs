using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-06: the Board's words from the fixtures of frames 2 and 5 (main/Board.png, main/BoardLight.png) and slice S6.</summary>
public sealed class BoardDisplayTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 5, 0, TimeSpan.Zero);

    [Fact]
    public void Lane_LiveFixture_IsFrame2sLane()
    {
        using var repo = AppFixtures.Live();

        var lane = BoardDisplay.Lane(AppFixtures.Read(repo).Active!);

        Assert.Equal(("Export invoices as CSV", "2 of 5 delivered", 0.4), (lane.Title, lane.Progress, lane.ProgressFraction));
        Assert.Equal(("Working on: Stream large exports in pages of 1,000", RunningTone.Working), (lane.Running, lane.RunningTone));
        Assert.Equal(("$4.68", "$15.00", "/ $15.00", false), (lane.Spent, lane.Limit, lane.Cap, lane.IsStuck));
        Assert.InRange(lane.SpendFraction!.Value, 0.31, 0.32);
        Assert.Equal("Spent $4.68 of the $15.00 spending limit", lane.SpendName);
        Assert.Equal("2 of 5 delivered, Working on: Stream large exports in pages of 1,000", lane.ProgressName);
    }

    [Fact]
    public void Lane_LiveFixture_CardsInTheirColumnsInSpecOrder()
    {
        using var repo = AppFixtures.Live();

        var cards = BoardDisplay.Lane(AppFixtures.Read(repo).Active!).Cards;

        Assert.Equal(["T01", "T02", "T03", "T04", "T05"], cards.Select(c => c.Key));
        Assert.Equal(["Delivered", "Delivered", "Building", "Ready", "Ready"], cards.Select(c => ShellText.Columns[c.Column]));
        // M3-22h (owner, gap5): every card is full, the delivered ones included.
        Assert.All(cards, c => Assert.Equal(CardSize.Full, c.Size));
        Assert.Equal(["1", "2", "3", "4", "5"], cards.Select(c => c.Number));
        Assert.Equal([0, 1, 2, 3, 4], cards.Select(c => c.Order));
        var t03 = cards[2];
        Assert.Equal(("Stream large exports in pages of 1,000", null, CardTone.Plain, "Second try"), (t03.Title, t03.Badge, t03.Tone, t03.Footer));
        Assert.StartsWith("$", t03.Spend, StringComparison.Ordinal);
        Assert.StartsWith("Stream large exports in pages of 1,000 · Building · Second try · " + t03.Spend, t03.AutomationName, StringComparison.Ordinal);
        Assert.True(cards[0].IsDelivered);
        Assert.StartsWith("CSV serializer · Delivered · First try · " + cards[0].Spend, cards[0].AutomationName, StringComparison.Ordinal);
        Assert.Equal(("Task 1, delivered", null), (cards[0].NumberName, cards[0].After));
    }

    [Fact]
    public void Lane_BlockedFixture_IsFrame5sStuckLane()
    {
        using var repo = AppFixtures.Blocked();

        var lane = BoardDisplay.Lane(AppFixtures.Read(repo).Active!);

        Assert.Equal(("3 of 5 delivered", true), (lane.Progress, lane.IsStuck));
        Assert.Equal(("Stuck on Add an Export button to the invoice list · waiting for you", RunningTone.Stuck), (lane.Running, lane.RunningTone));
        var t04 = lane.Cards.Single(c => c.Key == "T04");
        Assert.Equal(("Reviewing", CardSize.Full, "Stuck", CardTone.Stuck, "Turned down 3 times"),
            (ShellText.Columns[t04.Column], t04.Size, t04.Badge, t04.Tone, t04.Footer));
        Assert.Equal(["Delivered", "Delivered", "Delivered", "Reviewing", "Ready"], lane.Cards.Select(c => ShellText.Columns[c.Column]));
    }

    [Fact]
    public void Lane_LockNotLive_IsStoppedInPlainWords()
    {
        using var repo = AppFixtures.Live();

        var lane = BoardDisplay.Lane(AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)).Active!);

        Assert.Equal((BoardText.NotRunning, RunningTone.Stopped), (lane.Running, lane.RunningTone));
    }

    [Fact]
    public void Lane_NoCap_ShowsTheSpendAlone()
    {
        using var repo = AppFixtures.Live();

        var lane = BoardDisplay.Lane(AppFixtures.Read(repo, AppFixtures.Options(cap: null)).Active!);

        Assert.Equal(("$4.68", null, null), (lane.Spent, lane.Cap, lane.SpendFraction));
        Assert.Equal("Spent $4.68", lane.SpendName);
    }

    [Theory]
    [InlineData(DTS.NeedsYou, CardBadge.NeedsYou, "Waiting for you", CardTone.Waiting)]
    [InlineData(DTS.Blocked, CardBadge.Blocked, "Stuck", CardTone.Stuck)]
    [InlineData(DTS.ChangesRequested, CardBadge.None, "Changes requested", CardTone.Info)]
    public void Card_WaitingStuckOrSentBack_IsFullWithItsBadge(DTS status, CardBadge badge, string words, CardTone tone)
    {
        var card = BoardDisplay.Card(Task(status, BoardColumn.Building, badge, attempt: 2), 0);

        Assert.Equal((CardSize.Full, words, tone, "Second try"), (card.Size, card.Badge, card.Tone, card.Footer));
    }

    [Fact]
    public void Card_TodoInReady_IsFullWithNoTryOrBadge_M3_22d()
    {
        var card = BoardDisplay.Card(Task(DTS.Todo, BoardColumn.Ready, CardBadge.None, attempt: 0, usd: 0.5m), 3);

        Assert.Equal((CardSize.Full, null, null, "$0.50", 3), (card.Size, card.Badge, card.Footer, card.Spend, card.Order));
    }

    [Fact]
    public void Card_InFlightBeforeItsFirstTry_HasNoTryAndNoSpend()
    {
        var card = BoardDisplay.Card(Task(DTS.InReview, BoardColumn.Reviewing, CardBadge.None, attempt: 0, usd: 0m), 0);

        Assert.Equal((CardSize.Full, null, null), (card.Size, card.Footer, card.Spend));
    }

    [Fact]
    public void Card_Delivered_KeepsNoBadgeEvenIfTheFileSaysChangesRequested()
    {
        var card = BoardDisplay.Card(Task(DTS.ChangesRequested, BoardColumn.Delivered, CardBadge.None, attempt: 2), 0);

        Assert.Equal((CardSize.Full, null, true), (card.Size, card.Badge, card.IsDelivered));
    }

    [Theory]
    [InlineData(1, "First try")]
    [InlineData(2, "Second try")]
    [InlineData(3, "Third try")]
    [InlineData(5, "Fifth try")]
    [InlineData(7, "Try 7")]
    public void Try_IsThePlainWord(int attempt, string expected) => Assert.Equal(expected, BoardText.Try(attempt));

    [Theory]
    [InlineData(1, "Turned down once")]
    [InlineData(3, "Turned down 3 times")]
    public void TurnedDown_CountsInWords(int times, string expected) => Assert.Equal(expected, BoardText.TurnedDown(times));

    [Fact]
    public void WaitingFor_PendingApproval_IsFrame2sLine() =>
        Assert.Equal("Waiting for you: a command", BoardText.WaitingFor(BoardText.WaitingWhat(NeedsYouKind.PendingApproval)));

    [Fact]
    public void Queue_BaseFixture_IsInLineInOrderWithPlanStatus()
    {
        using var repo = AppFixtures.Base();

        var rows = BoardDisplay.Queue(AppFixtures.Read(repo).Queue);

        Assert.Equal(["1", "2", "3"], rows.Select(r => r.Position));
        Assert.Equal(["Rate-limit login attempts", "Export invoices as CSV", "Multi-currency totals"], rows.Select(r => r.Title));
        Assert.Equal(["5 tasks", "5 tasks", "The AI has 2 questions for you"], rows.Select(r => r.Detail));
        Assert.Equal(["Plan approved · starts next", "Plan not approved yet", "Plan not approved yet"], rows.Select(r => r.Status));
        Assert.Equal([false, true, true], rows.Select(r => r.StatusIsInfo));
        Assert.Equal("Open Rate-limit login attempts", rows[0].OpenName);
    }

    [Fact]
    public void Queue_SecondApprovedPlan_IsApprovedWithoutStartsNext()
    {
        var items = new[]
        {
            new QueueItem(1, "021", "First", QueueStatus.Approved, 2, 0),
            new QueueItem(2, "022", "Second", QueueStatus.Approved, 1, 0),
            new QueueItem(3, "023", "Third", QueueStatus.Planning, 0, 0),
        };

        var rows = BoardDisplay.Queue(items);

        Assert.Equal(["Plan approved · starts next", "Plan approved", "Plan not approved yet"], rows.Select(r => r.Status));
        Assert.Equal(["2 tasks", "1 task", "The AI is planning it"], rows.Select(r => r.Detail));
    }

    [Fact]
    public void Ideas_BaseFixture_IsTitleAndTheDayItWasAdded()
    {
        using var repo = AppFixtures.Base();

        var ideas = BoardDisplay.Ideas(AppFixtures.Read(repo).Ideas, Now);

        Assert.Equal([new IdeaRow("Dark theme for PDF invoices", "Idea · added 8 Dec") { SpecId = "014" }], ideas);
    }

    [Theory]
    [InlineData("2025-03-01", "Idea · added 1 Mar 2025")]
    [InlineData(null, "Idea")]
    [InlineData("soon", "Idea")]
    public void IdeaAdded_OtherYearOrNoDate(string? date, string expected) => Assert.Equal(expected, BoardText.IdeaAdded(date, Now));

    [Fact]
    public void NoFeatureBody_FirstInLineApproved_SaysItIsNext()
    {
        using var repo = AppFixtures.Base();

        Assert.Equal("Rate-limit login attempts is next in line.", BoardDisplay.NoFeatureBody(AppFixtures.Read(repo).Queue));
    }

    [Fact]
    public void NoFeatureBody_FirstInLineWaitsForAnswers_SaysSoWithoutIds() =>
        Assert.Equal("Multi-currency totals starts by itself once its plan is approved. The AI is waiting for 2 answers.",
            BoardDisplay.NoFeatureBody([new QueueItem(1, "013", "Multi-currency totals", QueueStatus.Planning, 0, 2)]));

    [Fact]
    public void NoFeatureBody_NothingInLine_IsHowToStart() => Assert.Equal(ShellText.NoFeatureBody, BoardDisplay.NoFeatureBody([]));

    [Fact]
    public void QueueCaption_FollowsTheLane()
    {
        using var live = AppFixtures.Live();
        using var blocked = AppFixtures.Blocked();

        Assert.Equal(BoardText.InLineRunning, BoardDisplay.QueueCaption(AppFixtures.Read(live).Active));
        Assert.Equal(BoardText.InLineStuck, BoardDisplay.QueueCaption(AppFixtures.Read(blocked).Active));
        Assert.Equal(ShellText.QueueOneAtATime, BoardDisplay.QueueCaption(null));
    }

    private static TaskCard Task(DTS status, BoardColumn column, CardBadge badge, int attempt, decimal usd = 1.52m, int rejections = 0) =>
        new("T03", "Stream large exports", column, badge, status, null, attempt, rejections, null, null, usd, null, null, null);
}

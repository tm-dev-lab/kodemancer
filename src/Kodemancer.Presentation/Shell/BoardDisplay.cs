using Kodemancer.Presentation.Board;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Presentation.Shell;

/// <summary>One line (Ready, Delivered) or the full card (in flight, or with a badge; slice S8).</summary>
public enum CardSize
{
    Compact,
    Full,
}

/// <summary>The badge's colour family: none, warning (waiting), error (stuck), info (changes requested).</summary>
public enum CardTone
{
    Plain,
    Waiting,
    Stuck,
    Info,
}

/// <summary>The running line's dot and colour: working (success), waiting (warning), stuck (error text), stopped (muted).</summary>
public enum RunningTone
{
    None,
    Working,
    Waiting,
    Stuck,
    Stopped,
}

/// <summary>
/// One card as drawn: <see cref="Key"/> is the task id (the view keeps one element per key so a move animates; never shown),
/// <see cref="Column"/> indexes <see cref="ShellText.Columns"/>, <see cref="Order"/> is the task's place in the spec.
/// </summary>
public sealed record CardDisplay(string Key, int Column, int Order, CardSize Size, string Title, string? Badge, CardTone Tone,
    string? Footer, string? Spend)
{
    public bool IsDelivered => Column == (int)BoardColumn.Delivered;

    public bool IsFull => Size == CardSize.Full;

    /// <summary>M3-24: the info chip "Decided alone · 2" (gap2/AutonomousConsent inset); null when nothing was decided alone.</summary>
    public string? DecidedAlone { get; init; }

    /// <summary>The chip's words for Narrator ("Decided alone 2 times"); null without a chip.</summary>
    public string? DecidedAloneName { get; init; }

    /// <summary>What Narrator reads: the title, the column, then the badge, the chip, the try and the spend.</summary>
    public string AutomationName => ShellText.Join(new[] { Title, ShellText.Columns[Column], Badge, DecidedAloneName, Footer, Spend }.OfType<string>());
}

/// <summary>The active feature's lane as drawn (frames 2 and 5).</summary>
public sealed record LaneDisplay(
    string SpecId,
    string Title,
    string Progress,
    double ProgressFraction,
    string? Running,
    RunningTone RunningTone,
    string Spent,
    string? Limit,
    double? SpendFraction,
    bool IsStuck,
    IReadOnlyList<CardDisplay> Cards)
{
    /// <summary>"/ $15.00" after the spend (frame 2), from the spending limit "$15.00"; none without a limit.</summary>
    public string? Cap => Limit is null ? null : BoardText.OfCap(Limit);

    /// <summary>What Narrator reads for the progress row (a polite live region).</summary>
    public string ProgressName => Running is null ? Progress : Progress + ", " + Running;

    /// <summary>What Narrator reads for the spend (a polite live region), in words: "Spent $4.68 of the $15.00 spending limit".</summary>
    public string SpendName => BoardText.SpentName(Spent, Limit);

    /// <summary>M3-24: the feature has its own Autonomous consent (the switch reads Autonomous); otherwise Guided.</summary>
    public bool Autonomous { get; init; }

    /// <summary>The spend so far as a number (the consent dialog's note and its limit check).</summary>
    public decimal SpentUsd { get; init; }

    /// <summary>The cap the run was given, if any (the consent dialog's prefill).</summary>
    public decimal? LimitUsd { get; init; }
}

/// <summary>
/// A row of "In line" (frame 2): its place, title, detail and plan status; Open is M3-14's (drawn disabled). Narrator
/// reads the row's own texts in order, so the row has no name of its own.
/// </summary>
public sealed record QueueRow(string Position, string Title, string Detail, string Status, bool StatusIsInfo)
{
    public string OpenName => BoardText.Open + " " + Title;
}

/// <summary>An idea card (frame 2): the title and "Idea · added 8 Dec" (Narrator reads both texts).</summary>
public sealed record IdeaRow(string Title, string Added);

/// <summary>
/// M3-06: the Board's snapshot as display records. Pure: the same snapshot gives the same words, so every rule here is
/// tested on Linux and the view only draws. Ids stay keys; the words are the frames'.
/// </summary>
public static class BoardDisplay
{
    public static LaneDisplay Lane(LaneView lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        var cards = lane.Cards.Select((c, i) => Card(c, i)).ToList();
        var progress = lane.Total > 0 ? (double)lane.Delivered / lane.Total : 0;
        var (running, tone) = Running(lane);
        var limit = lane.Spend.CapUsd is { } c ? BoardText.Usd(c) : null;
        var fraction = lane.Spend.Fraction is { } f ? Math.Clamp(f, 0, 1) : (double?)null;
        return new LaneDisplay(lane.SpecId, lane.Title, BoardText.Delivered(lane.Delivered, lane.Total), progress, running, tone,
            BoardText.Usd(lane.Spend.Usd), limit, fraction, lane.Running?.Kind == RunningKind.Blocked, cards)
        {
            Autonomous = lane.Consent is not null,
            SpentUsd = lane.Spend.Usd,
            LimitUsd = lane.Spend.CapUsd,
        };
    }

    /// <summary>
    /// The task in flight and any task that waits for you are full; the rest stay one line (slice S8). A NEEDS_YOU or
    /// BLOCKED task keeps its column with a badge (M3-04's table); CHANGES_REQUESTED is an info badge (owner, M3-00a).
    /// M3-24: a task with decisions taken alone is full too, so its "Decided alone · N" chip shows in every column (a
    /// delivered one included: the decisions stay true after delivery); the chip sits beside any badge.
    /// </summary>
    public static CardDisplay Card(TaskCard card, int order)
    {
        ArgumentNullException.ThrowIfNull(card);
        var (badge, tone) = card.Badge switch
        {
            CardBadge.NeedsYou => (BoardText.WaitingForYou, CardTone.Waiting),
            CardBadge.Blocked => (BoardText.Stuck, CardTone.Stuck),
            _ when card.Column != BoardColumn.Delivered && card.Status == DTS.ChangesRequested => (BoardText.ChangesRequested, CardTone.Info),
            _ => ((string?)null, CardTone.Plain),
        };
        var inFlight = card.Column is BoardColumn.Building or BoardColumn.Testing or BoardColumn.Reviewing;
        var alone = card.DecidedAlone > 0;
        if (!inFlight && badge is null && !alone)
            return new CardDisplay(card.TaskId, (int)card.Column, order, CardSize.Compact, card.Title, null, CardTone.Plain, null, null);
        var footer = card.Badge == CardBadge.Blocked && card.Rejections > 0 ? BoardText.TurnedDown(card.Rejections)
            : card.Attempt > 0 ? BoardText.Try(card.Attempt)
            : null;
        var spend = card.Usd > 0 ? BoardText.Usd(card.Usd) : null;
        return new CardDisplay(card.TaskId, (int)card.Column, order, CardSize.Full, card.Title, badge, tone, footer, spend)
        {
            DecidedAlone = alone ? AutonomyText.DecidedAlone(card.DecidedAlone) : null,
            DecidedAloneName = alone ? AutonomyText.DecidedAloneName(card.DecidedAlone) : null,
        };
    }

    /// <summary>
    /// The lane's running line: "Working on: …" while the run lock is live (<c>gap1/CloseRunning</c>), "Waiting for you: …"
    /// (frame 2), "Stuck on … · waiting for you" (frame 5), or a stopped run's plain words; none before the first task starts.
    /// </summary>
    public static (string? Text, RunningTone Tone) Running(LaneView lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        if (lane.Running is not { } line)
            return (null, RunningTone.None);
        var task = line.TaskId is { } id ? lane.Cards.FirstOrDefault(c => c.TaskId == id) : null;
        return line.Kind switch
        {
            RunningKind.Running => (task is null ? BoardText.WorkingOnFeature : BoardText.WorkingOn(task.Title), RunningTone.Working),
            RunningKind.WaitingForYou => (BoardText.WaitingFor(BoardText.WaitingWhat(task?.WaitingFor)), RunningTone.Waiting),
            RunningKind.Blocked => (BoardText.StuckOn(task?.Title ?? lane.Title), RunningTone.Stuck),
            _ => (BoardText.NotRunning, RunningTone.Stopped),
        };
    }

    /// <summary>
    /// "In line" rows in the persisted order (M3-08's <c>QueueOrder</c>): the first approved plan "starts next", the rest
    /// "Plan approved"; a plan still being written or waiting is "Plan not approved yet" (info, frame 2).
    /// </summary>
    public static IReadOnlyList<QueueRow> Queue(IReadOnlyList<QueueItem> queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        var rows = new List<QueueRow>(queue.Count);
        var nextShown = false;
        foreach (var item in queue)
        {
            var detail = item.PlannerQuestions > 0 ? BoardText.Questions(item.PlannerQuestions)
                : item.TaskCount > 0 ? BoardText.Tasks(item.TaskCount)
                : BoardText.AiIsPlanning;
            var (status, info) = item.Status switch
            {
                QueueStatus.Approved when !nextShown => (BoardText.PlanApprovedStartsNext, false),
                QueueStatus.Approved => (BoardText.PlanApproved, false),
                QueueStatus.Active => (BoardText.AlreadyStarted, false),
                _ => (BoardText.PlanNotApproved, true),
            };
            nextShown |= item.Status == QueueStatus.Approved;
            rows.Add(new QueueRow(item.Position.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Title, detail, status, info));
        }
        return rows;
    }

    public static IReadOnlyList<IdeaRow> Ideas(IReadOnlyList<IdeaItem> ideas, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ideas);
        return ideas.Select(i => new IdeaRow(i.Title, BoardText.IdeaAdded(i.Date, now))).ToList();
    }

    /// <summary>The caption beside "In line": frame 5's while the feature is stuck, frame 2's while one is active, else S6's.</summary>
    public static string QueueCaption(LaneView? lane) => lane is null ? ShellText.QueueOneAtATime
        : lane.Running?.Kind == RunningKind.Blocked ? BoardText.InLineStuck
        : BoardText.InLineRunning;

    /// <summary>The no-feature body (slice S6 in plain words): what comes next, or how to start.</summary>
    public static string NoFeatureBody(IReadOnlyList<QueueItem> queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        if (queue.Count == 0)
            return ShellText.NoFeatureBody;
        var first = queue[0];
        return BoardText.NextInLine(first.Title, first.Status is QueueStatus.Approved or QueueStatus.Active, first.PlannerQuestions);
    }
}

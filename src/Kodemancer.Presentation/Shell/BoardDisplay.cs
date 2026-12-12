using Kodemancer.Presentation.Board;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// The card's size. M3-22h (owner, gap5/BoardFinalCheck): every card is the full card, a delivered one included (slice S8's
/// one-line Delivered card is gone); the type stays so the view and the tests name the size they draw.
/// </summary>
public enum CardSize
{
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

    /// <summary>M3-24 (gap3/Paused): "Paused at a safe point · nothing is lost", muted with the pause glyph.</summary>
    Paused,
}

/// <summary>
/// One card as drawn: <see cref="Key"/> is the task id (the view keeps one element per key so a move animates; never shown),
/// <see cref="Column"/> indexes <see cref="ShellText.Columns"/>, <see cref="Order"/> is the task's place in the spec.
/// </summary>
public sealed record CardDisplay(string Key, int Column, int Order, CardSize Size, string Title, string? Badge, CardTone Tone,
    string? Footer, string? Spend)
{
    public bool IsDelivered => Column == (int)BoardColumn.Delivered;

    /// <summary>M3-24: the info chip "Decided alone · 2" (gap2/AutonomousConsent inset); null when nothing was decided alone.</summary>
    public string? DecidedAlone { get; init; }

    /// <summary>M3-12: the card opens its task on the Review page (delivered, approved, or waiting for your acceptance).</summary>
    public bool Reviewable { get; init; }

    /// <summary>The chip's words for Narrator ("Decided alone 2 times"); null without a chip.</summary>
    public string? DecidedAloneName { get; init; }

    /// <summary>M3-22d: the task's number in the plan, in the card's round pill ("2"); empty when unknown.</summary>
    public string Number { get; init; } = string.Empty;

    /// <summary>M3-22d: "After task 1" at the right of a waiting card's top row; null when it waits for no task.</summary>
    public string? After { get; init; }

    /// <summary>M3-22d: "Proof: the cart test", the card's muted last line; null when the task has no proof to name.</summary>
    public string? Proof { get; init; }

    /// <summary>M3-22d (gap4/BoardStopped): a card of a stopped lane that waits for the stuck task, drawn at 62%.</summary>
    public bool Dimmed { get; init; }

    /// <summary>M3-22d (gap4/DecidedAlone): the rows the "Decided alone · N" link opens; their count is the link's N.</summary>
    public IReadOnlyList<DecisionRow> Decisions { get; init; } = [];

    /// <summary>M3-22d: the flyout's line under its title, "Task 1 · Set up the Node.js project with TypeScript".</summary>
    public string DecisionsTask { get; init; } = string.Empty;

    /// <summary>M3-22d: the link's Narrator name, "Decided alone once: show what was decided".</summary>
    public string? DecidedAloneOpen { get; init; }

    public bool HasNumber => Number.Length > 0;

    /// <summary>M3-22h (gap5/BoardFinalCheck): what Narrator reads for the number pill: "Task 1, delivered", or "Task 3".</summary>
    public string NumberName => HasNumber ? BoardText.TaskNumberName(Number, IsDelivered) : string.Empty;

    /// <summary>The "Decided alone · N" link shows (its own row under a thin rule).</summary>
    public bool HasDecisions => Decisions.Count > 0;

    /// <summary>The top row's right side: the try ("First try") on a started card, else "After task N" (gap4).</summary>
    public string? Corner => Footer ?? After;

    /// <summary>What Narrator reads: the title, the column, then the badge, the chip, the try, the spend, the order and the proof.</summary>
    public string AutomationName => ShellText.Join(new[] { Title, ShellText.Columns[Column], Badge, DecidedAloneName, Footer, Spend, Footer is null ? After : null,
        Proof, Dimmed ? BoardText.Waits : null }.OfType<string>());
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

    /// <summary>M3-24 review F-02: the raise flyout's figures (<see cref="AutonomyDisplay.RaiseFor"/>); null when no raise can take effect.</summary>
    public RaiseFigures? Raise { get; init; }

    /// <summary>
    /// M3-24 (gap3/AutonomousRunning): the run line's muted second part, "Runs on its own; you are asked only if it cannot go
    /// on", while an Autonomous feature runs; null otherwise.
    /// </summary>
    public string? RunNote { get; init; }

    /// <summary>M3-24 (gap3/SpendingWarning): the spend reached 80% of a set limit, so the lane's bar is amber.</summary>
    public bool Warn { get; init; }

    /// <summary>M3-09: tokens per model behind Show details ("gpt-5 742k · $2.10"), by model name.</summary>
    public IReadOnlyList<string> ModelLines { get; init; } = [];

    /// <summary>M3-09: the spend log's unreadable lines, said behind Show details; null when every line was read.</summary>
    public string? SkippedNote { get; init; }

    /// <summary>M3-09 (M3-27): a plain line when a model has no price, always shown (never only behind details); M3-35: no model name.</summary>
    public IReadOnlyList<string> NoPrice { get; init; } = [];

    /// <summary>M3-35: which model on which AI service has no price, behind Show details.</summary>
    public IReadOnlyList<string> NoPriceDetails { get; init; } = [];

    /// <summary>M3-09: the spend log could not be read (the last figures stay), with its code; null when it was read.</summary>
    public string? SpendProblem { get; init; }

    /// <summary>M3-09: Show details has something to show.</summary>
    public bool HasSpendDetails => ModelLines.Count > 0 || NoPriceDetails.Count > 0 || SkippedNote is not null || SpendProblem is not null;

    /// <summary>M3-13: every planned task is delivered: the lane links to the final check.</summary>
    public bool AtFinalCheck { get; init; }

    /// <summary>M3-22h: the running line is the final check's: a spinner while it runs, a check once it passed.</summary>
    public FinalLine FinalLine { get; init; }

    /// <summary>
    /// M3-22d (gap4/BoardStopped): the lane of a feature that stopped on its own, kept while no other feature runs: a red-tinted
    /// border, the "Stopped" badge, "Ran on its own" in place of the switch, and read-only cards.
    /// </summary>
    public bool Stopped { get; init; }

    /// <summary>M3-22d: the stopped lane's muted end of the run line, "the work so far is kept"; null otherwise.</summary>
    public string? StoppedNote { get; init; }
}

/// <summary>
/// A row of "In line" (frame 2): its place, title, detail and plan status; Open is M3-14's (drawn disabled). Narrator
/// reads the row's own texts in order, so the row has no name of its own.
/// </summary>
public sealed record QueueRow(string Position, string Title, string Detail, string Status, bool StatusIsInfo)
{
    /// <summary>M3-14: the feature's key, for "Open" (never shown).</summary>
    public string SpecId { get; init; } = string.Empty;

    public string OpenName => BoardText.Open + " " + Title;
}

/// <summary>An idea card (frame 2): the title and "Idea · added 8 Dec" (Narrator reads both texts).</summary>
public sealed record IdeaRow(string Title, string Added)
{
    /// <summary>M3-14: the idea's key, for "Plan this" (never shown).</summary>
    public string SpecId { get; init; } = string.Empty;

    /// <summary>M3-14: "Plan this" is on (off without an AI service or while another plan is worked on; the reason shows above the ideas).</summary>
    public bool CanPlan { get; init; } = true;

    /// <summary>What Narrator reads for "Plan this": "Plan this: Dark theme for PDF invoices".</summary>
    public string PlanName => ConversationText.PlanThis + ": " + Title;
}

/// <summary>
/// M3-06: the Board's snapshot as display records. Pure: the same snapshot gives the same words, so every rule here is
/// tested on Linux and the view only draws. Ids stay keys; the words are the frames'.
/// </summary>
public static class BoardDisplay
{
    /// <param name="paused">M3-24: the project's one Pause is on (the run line and the card in flight say so).</param>
    /// <param name="zone">M3-22d: the time zone of the "Decided alone" times; the computer's own by default.</param>
    public static LaneDisplay Lane(LaneView lane, bool paused = false, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(lane);
        var (running, tone) = Running(lane, paused);
        // M3-24 (gap3/Paused): the task that was being built shows its try with "work kept"; resuming continues that try.
        var kept = tone == RunningTone.Paused ? lane.Running?.TaskId : null;
        var autonomous = lane.Consent is not null;
        var cards = lane.Cards.Select((c, i) => Card(c, i, c.TaskId == kept, autonomous, zone) with { Reviewable = Review.ReviewReader.IsReviewable(c) }).ToList();
        var progress = lane.Total > 0 ? (double)lane.Delivered / lane.Total : 0;
        var limit = lane.Spend.CapUsd is { } c ? BoardText.Usd(c) : null;
        var fraction = lane.Spend.Fraction is { } f ? Math.Clamp(f, 0, 1) : (double?)null;
        return new LaneDisplay(lane.SpecId, lane.Title, BoardText.Delivered(lane.Delivered, lane.Total), progress, running, tone,
            BoardText.Usd(lane.Spend.Usd), limit, fraction, lane.Running?.Kind == RunningKind.Blocked, cards)
        {
            Autonomous = lane.Consent is not null,
            SpentUsd = lane.Spend.Usd,
            LimitUsd = lane.Spend.CapUsd,
            Raise = AutonomyDisplay.RaiseFor(lane),
            RunNote = FinalPanelDisplay.LineOf(lane, tone) != FinalLine.None ? BoardText.NothingNeedsYou // M3-22h
                : lane.Consent is not null && tone == RunningTone.Working ? AutonomyText.RunsOnItsOwn : null,
            FinalLine = FinalPanelDisplay.LineOf(lane, tone),
            Warn = Warns(lane.Spend.Fraction),
            ModelLines = lane.TokensPerModel.Select(SpendText.ModelLine).ToList(),
            SkippedNote = lane.Spend.SkippedLines > 0 ? SpendText.Skipped(lane.Spend.SkippedLines) : null,
            NoPrice = SpendText.NoPricePlain(lane.Unpriced),
            NoPriceDetails = lane.Unpriced.Select(SpendText.NoPrice).ToList(),
            SpendProblem = lane.Problems.LastOrDefault(p => p.File?.EndsWith(".spend.jsonl", StringComparison.Ordinal) == true) is { } bad
                ? SpendText.Unreadable(bad.Code) : null,
            AtFinalCheck = lane.AtFinalCheck,
        };
    }

    /// <summary>
    /// Slice S6's line under "No feature is running": "Last delivered: Export invoices as CSV · 5 tasks · $9.84 · added to your
    /// project"; the spend is left out when unknown (M3-35: no branch name or commit).
    /// </summary>
    /// <remarks>Review F-03: the branch named is the feature's own base branch (<see cref="DeliveredFeature.BaseBranch"/>), never the one checked out now.</remarks>
    public static string LastDelivered(DeliveredFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        var branch = feature.BaseBranch ?? "main"; // only the held words use it (M3-33 rewrites them)
        var parts = new List<string> { BoardText.LastDeliveredPrefix + feature.Title, BoardText.Tasks(feature.Tasks) };
        if (feature.Usd is { } usd)
            parts.Add(BoardText.Usd(usd));
        // M3-35: "your project", never a branch name or a commit on the main path (the held words are M3-33's).
        if (feature.Handoff is { IsDelivered: true })
            parts.Add(Finish.FinishText.AddedToYourProject);
        else if (feature.Handoff is { IsHeld: true })
            parts.Add(Finish.FinishText.HeldShort);
        else if (feature.Handoff is { IsDelivered: false })
            parts.Add(Finish.FinishText.NotAddedYet);
        return ShellText.Join(parts);
    }

    /// <summary>M3-24 (gap3/SpendingWarning): both spend bars turn amber from 80% of a set limit (no limit: no bar, no warning).</summary>
    public static bool Warns(double? fraction) => fraction >= 0.8;

    /// <summary>
    /// Every card is full (M3-22h; slice S8's one-line Delivered card is gone). A NEEDS_YOU or
    /// BLOCKED task keeps its column with a badge (M3-04's table); CHANGES_REQUESTED is an info badge (owner, M3-00a).
    /// M3-24: a task with decisions taken alone is full too, so its "Decided alone · N" chip shows in every column (a
    /// delivered one included: the decisions stay true after delivery); the chip sits beside any badge.
    /// </summary>
    /// <param name="kept">M3-24: the task in flight when everything was paused; its footer adds "work kept" (gap3/Paused).</param>
    /// <param name="autonomous">M3-22d: the lane runs on its own, so the app's setup run is one of the "Decided alone" rows.</param>
    /// <remarks>
    /// M3-22d (gap4/BoardReadyCards): a Ready card is full too, with its number, the whole title (up to 3 lines), "After task N" and
    /// "Proof: …". M3-22h (owner, gap5/BoardFinalCheck): a delivered card is full as well, with its try, spend and proof; it never
    /// says "After task N" (its order no longer matters).
    /// </remarks>
    public static CardDisplay Card(TaskCard card, int order, bool kept = false, bool autonomous = false, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        var (badge, tone) = card.Badge switch
        {
            CardBadge.NeedsYou => (BoardText.WaitingForYou, CardTone.Waiting),
            CardBadge.Blocked => (BoardText.Stuck, CardTone.Stuck),
            _ when card.Column != BoardColumn.Delivered && card.Status == DTS.ChangesRequested => (BoardText.ChangesRequested, CardTone.Info),
            _ => ((string?)null, CardTone.Plain),
        };
        var rows = DecidedAloneDisplay.Rows(card, autonomous, zone);
        var alone = rows.Count > 0;
        var number = card.Number > 0 ? card.Number.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;
        var footer = card.Badge == CardBadge.Blocked && card.Rejections > 0 ? BoardText.TurnedDown(card.Rejections)
            : card.Attempt > 0 ? BoardText.Try(card.Attempt)
            : null;
        if (kept)
            footer = footer is null ? AutonomyText.WorkKept : ShellText.Join([footer, AutonomyText.WorkKept]);
        // M3-09: a task that has started shows its spend, $0.00 included (a model with no price is said on the lane).
        var spend = card.Usd > 0 || card.Attempt > 0 ? BoardText.Usd(card.Usd) : null;
        return new CardDisplay(card.TaskId, (int)card.Column, order, CardSize.Full, card.Title, badge, tone, footer, spend)
        {
            DecidedAlone = alone ? AutonomyText.DecidedAlone(rows.Count) : null,
            DecidedAloneName = alone ? AutonomyText.DecidedAloneName(rows.Count) : null,
            DecidedAloneOpen = alone ? AutonomyText.DecidedAloneOpen(rows.Count) : null,
            Decisions = rows,
            DecisionsTask = card.Number > 0 ? AutonomyText.TaskOf(card.Number, card.Title) : card.Title,
            Number = number,
            After = card.After.Count > 0 && card.Column != BoardColumn.Delivered ? ConversationText.After(card.After) : null,
            Proof = BoardText.Proof(card.ProofName, card.FirstProof),
        };
    }

    /// <summary>
    /// The lane's running line: "Working on: …" while the run lock is live (<c>gap1/CloseRunning</c>), "Waiting for you: …"
    /// (frame 2), "Stuck on … · waiting for you" (frame 5), or a stopped run's plain words; none before the first task starts.
    /// </summary>
    public static (string? Text, RunningTone Tone) Running(LaneView lane, bool paused = false)
    {
        ArgumentNullException.ThrowIfNull(lane);
        // M3-24 (gap3/Paused): stopped by the Pause, not stuck and not waiting: "Paused at a safe point · nothing is lost".
        if (paused && lane.Running?.Kind is null or RunningKind.Stopped)
            return (AutonomyText.PausedLine, RunningTone.Paused);
        if (lane.Running is not { } line)
            return (null, RunningTone.None);
        // M3-22h (gap5/BoardFinalCheck): the final check, not "Working on the feature"; the Board adds the step from the live run.
        if (lane.FinalCheckRunning)
            return (BoardText.FinalRunning(null), RunningTone.Working);
        if (lane.FinalPassed && line.Kind == RunningKind.Running)
            return (BoardText.GoalsMetLine, RunningTone.Working);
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
            rows.Add(new QueueRow(item.Position.ToString(System.Globalization.CultureInfo.InvariantCulture), ConversationViewModel.FirstLine(item.Title), detail, status, info) { SpecId = item.SpecId });
        }
        return rows;
    }

    public static IReadOnlyList<IdeaRow> Ideas(IReadOnlyList<IdeaItem> ideas, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ideas);
        return ideas.Select(i => new IdeaRow(i.Title, BoardText.IdeaAdded(i.Date, now)) { SpecId = i.SpecId }).ToList();
    }

    /// <summary>
    /// The caption beside "In line": M3-24's while everything is paused (gap3/Paused) or while a feature that stopped on its own
    /// waits above (gap3/Parked); frame 5's while the feature is stuck, frame 2's while one is active, else S6's.
    /// </summary>
    public static string QueueCaption(LaneView? lane, bool paused = false, bool stopped = false) =>
        paused ? BoardText.InLinePaused
        : stopped ? BoardText.InLineWithStopped
        : lane is null ? ShellText.QueueOneAtATime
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

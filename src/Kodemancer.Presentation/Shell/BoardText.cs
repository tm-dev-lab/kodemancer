using System.Globalization;
using Kodemancer.Core.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-06: every word the Board's lane, cards, "In line" list and ideas show, as the approved frames draw them
/// (<c>docs/design/mockups/main/Board.png</c> and <c>BoardLight.png</c>; the running line from <c>gap1/CloseRunning</c>), in
/// the owner's plain vocabulary (Decision Log "Simple first frames"; BLUEPRINT principle 10): no spec or task ids, no
/// model names, tiers or token counts on the main path. One file, so a wording review reads one place.
/// </summary>
public static partial class BoardText
{
    // Lane header (frames 2 and 5).
    public const string ActiveFeature = "Active feature";
    public const string Guided = "Guided";
    public const string Autonomous = "Autonomous";
    public const string Spent = "Spent";

    // Card badges (frames 2 and 5; slice S8 for Changes requested, approved as an info badge).
    public const string WaitingForYou = "Waiting for you";
    public const string Stuck = "Stuck";
    public const string ChangesRequested = "Changes requested";
    public const string DeliveredCheck = "delivered";

    // Running line.
    public const string WorkingOnFeature = "Working on the feature";
    public const string NotRunning = "Not running right now";

    // In line (frames 2 and 5) and ideas.
    public const string InLineRunning = "One feature is built at a time; the next starts when the current one is delivered.";
    public const string InLineStuck = "The next feature waits until this one is delivered.";

    /// <summary>M3-24 (gap3/Paused): the header's word in place of "1 being built": "invoicer · paused · 2 in line".</summary>
    public const string HeaderPaused = "paused";

    /// <summary>M3-24 (gap3/Paused): In line while everything is paused.</summary>
    public const string InLinePaused = "Nothing starts while everything is paused. The order is kept.";

    /// <summary>M3-24 (gap3/Parked): In line while a feature that stopped on its own waits above.</summary>
    public const string InLineWithStopped = "A feature that stops on its own waits above; the others go on in this order.";
    public const string PlanApprovedStartsNext = "Plan approved · starts next";
    public const string PlanApproved = "Plan approved";
    public const string PlanNotApproved = "Plan not approved yet";
    public const string AlreadyStarted = "Already started · goes on next";
    public const string AiIsPlanning = "The AI is planning it";
    public const string Open = "Open";
    public const string Idea = "Idea";

    // No feature is running (slice S6, in plain words, without its actions: M3-14 adds them).
    public const string NoFeatureRunning = "No feature is running";

    /// <summary>"2 of 5 delivered".</summary>
    public static string Delivered(int delivered, int total) =>
        delivered.ToString(CultureInfo.InvariantCulture) + " of " + total.ToString(CultureInfo.InvariantCulture) + " delivered";

    /// <summary>"Working on: Stream large exports in pages of 1,000" (<c>gap1/CloseRunning</c>).</summary>
    public static string WorkingOn(string title) => "Working on: " + title;

    /// <summary>"Waiting for you: a command" (frame 2).</summary>
    public static string WaitingFor(string what) => "Waiting for you: " + what;

    /// <summary>"Stuck on Add an Export button to the invoice list · waiting for you" (frame 5).</summary>
    public static string StuckOn(string title) => "Stuck on " + title + " · waiting for you";

    /// <summary>What a task waits for, after "Waiting for you: " (frame 2 draws "a command"; the others are M3-00b's words).</summary>
    public static string WaitingWhat(NeedsYouKind? kind) => kind switch
    {
        NeedsYouKind.PendingApproval => "a command",
        NeedsYouKind.HostSetup => "a step on your computer",
        NeedsYouKind.NeedsScope => "a change outside the task",
        NeedsYouKind.Question => "a question",
        NeedsYouKind.ExternalEdit => "files changed outside Kodemancer",
        NeedsYouKind.Budget => "the spending limit",
        NeedsYouKind.WeakenedChecks => "weaker checks",
        _ => "the final check",
    };

    /// <summary>"First try", "Second try"... (the owner's "try" for an attempt; frame 2 draws "Second try").</summary>
    public static string Try(int attempt) => attempt switch
    {
        1 => "First try",
        2 => "Second try",
        3 => "Third try",
        4 => "Fourth try",
        5 => "Fifth try",
        _ => "Try " + attempt.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>"Turned down 3 times" (frame 5).</summary>
    public static string TurnedDown(int times) =>
        times == 1 ? "Turned down once" : "Turned down " + times.ToString(CultureInfo.InvariantCulture) + " times";

    /// <summary>"5 tasks".</summary>
    public static string Tasks(int count) => count == 1 ? "1 task" : count.ToString(CultureInfo.InvariantCulture) + " tasks";

    /// <summary>"The AI has 2 questions for you" (frame 2).</summary>
    public static string Questions(int count) => count == 1
        ? "The AI has a question for you"
        : "The AI has " + count.ToString(CultureInfo.InvariantCulture) + " questions for you";

    /// <summary>"Idea · added 8 Dec" (frame 2); the year shows when it is not this year's.</summary>
    public static string IdeaAdded(string? date, DateTimeOffset now)
    {
        if (date is null || !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return Idea;
        var format = day.Year == now.Year ? "d MMM" : "d MMM yyyy";
        return Idea + " · added " + day.ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>The no-feature body: what comes next, from the first feature in line (slice S6 without ids).</summary>
    public static string NextInLine(string title, bool approved, int questions)
    {
        if (approved)
            return title + " is next in line.";
        var body = title + " starts by itself once its plan is approved.";
        return questions switch
        {
            0 => body,
            1 => body + " The AI is waiting for an answer.",
            _ => body + " The AI is waiting for " + questions.ToString(CultureInfo.InvariantCulture) + " answers.",
        };
    }

    /// <summary>The spend figure, "$4.68" (tabular figures in the view).</summary>
    public static string Usd(decimal usd) => ShellText.Usd(usd);

    /// <summary>"/ $15.00" after the spend (frame 2), from the limit as shown ("$15.00").</summary>
    public static string OfCap(string limit) => "/ " + limit;

    /// <summary>The spend in words for Narrator: "Spent $4.68 of the $15.00 spending limit", or "Spent $4.68" without one.</summary>
    public static string SpentName(string spent, string? limit) =>
        limit is null ? Spent + " " + spent : Spent + " " + spent + " of the " + limit + " spending limit";

    // M3-22d (gap4/BoardReadyCards, BoardStopped).

    /// <summary>
    /// "Proof: the cart test" on a card and a plan row (gap4: "Proof:" fits one line in a Ready column). The planner's short name,
    /// else the first proof line as written; null when the task has neither.
    /// </summary>
    public static string? Proof(string? name, string? firstLine) =>
        (name ?? firstLine) is { Length: > 0 } shown ? "Proof: " + shown : null;

    /// <summary>The stopped lane's badge, in place of "Active feature" (gap4/BoardStopped).</summary>
    public const string StoppedBadge = "Stopped";

    /// <summary>The stopped lane's static mode words, in place of the switch: the lane is read-only.</summary>
    public const string RanOnItsOwn = "Ran on its own";

    /// <summary>In line beside a stopped lane (gap4/BoardStopped): nothing else is in line, so nothing "started".</summary>
    public const string InLineStoppedLane = "A feature that stops on its own keeps its place above; approved plans go on in order.";

    /// <summary>What Narrator adds to a dimmed card of a stopped lane: it waits for the stuck task.</summary>
    public const string Waits = "waits";

    // M3-13: the end of a feature on the Board.
    public const string LastDeliveredPrefix = "Last delivered: ";
    public const string SeeFinalCheck = "See the final check";
}

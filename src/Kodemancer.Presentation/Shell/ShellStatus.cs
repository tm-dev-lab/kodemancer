using System.Globalization;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>Where an open project is: being read for the first time, read, or not readable at all.</summary>
public enum ProjectPhase
{
    Opening,
    Ready,
    Failed,
}

/// <summary>The open project as the shell draws it: the feed's last good snapshot and its error, if any.</summary>
public sealed record ProjectView(string Name, string Root, ProjectPhase Phase, ProjectSnapshot? Snapshot, PresentationError? Error)
{
    /// <summary>The first spec whose state file could not be read (S7), if any.</summary>
    public SpecProblem? StateProblem => Snapshot?.Problems.FirstOrDefault(p => p.File is { } f
        && Path.GetFileName(Path.GetDirectoryName(f)) == "state" && f.EndsWith(".json", StringComparison.Ordinal));

    /// <summary>M3-28: the run the app hosts for this project, laid over the snapshot (none without a hosted session).</summary>
    public RunView Run { get; init; } = RunView.None;

    /// <summary>M3-28: the app hosts runs (a command-line run is then named as such on the lane).</summary>
    public bool HostsRuns { get; init; }

    /// <summary>M3-33: a fix is being planned for a held feature (the fix conversation is open on it, not approved yet).</summary>
    public FixingChip? Fixing { get; init; }
}

/// <summary>M3-33: what the title bar shows while a fix is planned: everything spent on the feature, and its limit when set.</summary>
public sealed record FixingChip(decimal? SpentUsd, decimal? CapUsd);

public enum ChipKind
{
    Hidden,
    Plain,
    Spinner,
    Live,
    Error,

    /// <summary>M3-24 (gap3/Paused): the one Pause is on and nothing runs (grey dot).</summary>
    Paused,

    /// <summary>M3-24: the Pause is on and the live run finishes its current step (info dot).</summary>
    Pausing,
}

/// <summary>The title bar's status chip (frame 2 and S4, S5, S7): text, the spend against the cap, a bar.</summary>
public sealed record TitleChip(ChipKind Kind, string Text, string? Spend, double? Fraction)
{
    public static readonly TitleChip None = new(ChipKind.Hidden, string.Empty, null, null);

    /// <summary>M3-24 (gap3, recommendation 8): the active feature runs Autonomous; the chip starts with "✦ Autonomous".</summary>
    public bool Autonomous { get; init; }

    /// <summary>M3-24 (gap3/SpendingWarning): the spend reached 80% of a set limit; the bar turns amber (no limit: no bar).</summary>
    public bool Warn { get; init; }

    /// <summary>M3-09 (M3-27): the active feature spent on a model with no price; the chip's tooltip and Narrator name say so.</summary>
    public string? NoPrice { get; init; }

    /// <summary>
    /// M3-09: what must change for the chip to be announced: its state word, the mode and a model with no price, not the
    /// amount (every cent is drawn, not read out) nor crossing 80% (the lane says that once: its notice, or a Guided feature's spend text).
    /// </summary>
    public string AnnounceKey => string.Join("|", Kind, Text, Autonomous, NoPrice);

    /// <summary>M3-09: the chip's visible no-price mark beside the amount (the sentence is its tooltip and in its name).</summary>
    public bool HasNoPrice => NoPrice is not null;

    /// <summary>M3-35 review F2: the chip's tooltip (its details layer): the plain line, then each model with no price, named.</summary>
    public string? NoPriceTip { get; init; }

    /// <summary>What Narrator reads (a polite live region): "Autonomous, Building, $4.68 / $15.00".</summary>
    public string AutomationName => string.Join(", ", new[] { Autonomous ? BoardText.Autonomous : null, Text, Spend, NoPrice }.OfType<string>());

    public static TitleChip For(ProjectView? project)
    {
        if (project is null)
            return None;
        if (project.Phase == ProjectPhase.Opening)
            return new(ChipKind.Spinner, ShellText.Opening(project.Name), null, null);
        if (project.Snapshot is not { } snapshot)
            return new(ChipKind.Error, ShellText.CantBeRead(project.Name), null, null);
        if (Overlay(project.Run, snapshot) is { } hosted)
            return hosted;
        if (snapshot.Active is { } lane)
        {
            var spend = lane.Spend.CapUsd is { } cap
                ? ShellText.Usd(lane.Spend.Usd) + " / " + ShellText.Usd(cap)
                : ShellText.Usd(lane.Spend.Usd);
            var fraction = lane.Spend.Fraction is { } f ? Math.Clamp(f, 0, 1) : (double?)null;
            // No feature number on the main path (Simple first): the frames' chip says only the state.
            var running = lane.Running?.Kind == RunningKind.Running;
            var (kind, word) = snapshot.Paused ? (running ? ChipKind.Pausing : ChipKind.Paused, running ? ShellText.Pausing : ShellText.Paused)
                // M3-22h (gap5/BoardFinalCheck): a spinner and "Final check running", then a green dot and "Adding to your project".
                : lane.FinalCheckRunning ? (ChipKind.Spinner, ShellText.FinalCheckRunning)
                : lane.FinalPassed && running ? (ChipKind.Live, ShellText.AddingToProject)
                : (lane.Running?.Kind == RunningKind.Blocked ? ChipKind.Error : ChipKind.Live, StateWord(lane));
            return new(kind, word, spend, fraction)
            {
                Autonomous = lane.Consent is not null,
                Warn = BoardDisplay.Warns(lane.Spend.Fraction),
                NoPrice = NoPriceOf(lane),
                NoPriceTip = NoPriceTipOf(lane),
            };
        }
        // M3-33: "Planning a fix $5.08 / $15.00" (no limit: the spent amount alone) while no feature is active.
        if (project.Fixing is { } fixing)
            return new(ChipKind.Live, Fix.FixText.PlanningAFix, fixing.SpentUsd is { } spent
                ? fixing.CapUsd is { } limit ? ShellText.Usd(spent) + " / " + ShellText.Usd(limit) : ShellText.Usd(spent) : null,
                fixing is { SpentUsd: { } s, CapUsd: { } c and > 0 } ? Math.Clamp((double)(s / c), 0, 1) : null)
            {
                Warn = fixing is { SpentUsd: { } w, CapUsd: { } l and > 0 } && BoardDisplay.Warns((double)(w / l)),
            };
        if (project.StateProblem is not null)
            return new(ChipKind.Error, ShellText.FeatureCantBeRead, null, null);
        // M3-22d (gap4/BoardStopped): a feature that stopped on its own is named, never "No active feature"; no bar (nothing runs).
        if (StoppedLaneDisplay.Pick(null, snapshot.Parked) is { } stopped)
            return new(stopped.Answered ? ChipKind.Paused : ChipKind.Error, stopped.Answered ? ShellText.StoppedGoesOnNext : ShellText.StoppedNeedsYou,
                ShellText.Usd(stopped.Lane.Spend.Usd), null)
            {
                NoPrice = NoPriceOf(stopped.Lane),
                NoPriceTip = NoPriceTipOf(stopped.Lane),
            };
        return new(ChipKind.Plain, ShellText.NoActiveFeature, null, null);
    }

    /// <summary>
    /// M3-28: the hosted run's own states, ahead of the files: starting, waiting for an answer, stopping, building before the
    /// lock is on disk, and a run that could not start. Null: the snapshot's chip.
    /// </summary>
    private static TitleChip? Overlay(RunView run, ProjectSnapshot snapshot)
    {
        var lane = snapshot.Active;
        var (kind, word) = run.Activity switch
        {
            RunActivity.Starting => (ChipKind.Spinner, RunText.Starting),
            RunActivity.WaitingForYou => (ChipKind.Live, BoardText.WaitingForYou),
            RunActivity.Stopping => (ChipKind.Pausing, snapshot.Paused ? ShellText.Pausing : RunText.Stopping),
            RunActivity.Building when lane?.Running?.Kind != RunningKind.Running => (ChipKind.Live, ShellText.Building),
            RunActivity.Failed => (ChipKind.Error, RunText.CouldNotStart),
            _ => ((ChipKind?)null, (string?)null),
        };
        if (kind is not { } k || word is null)
            return null;
        if (lane is null)
            return new(k, word, null, null);
        var spend = lane.Spend.CapUsd is { } cap ? ShellText.Usd(lane.Spend.Usd) + " / " + ShellText.Usd(cap) : ShellText.Usd(lane.Spend.Usd);
        var fraction = lane.Spend.Fraction is { } f ? Math.Clamp(f, 0, 1) : (double?)null;
        return new(k, word, spend, fraction) { Autonomous = lane.Consent is not null, Warn = BoardDisplay.Warns(lane.Spend.Fraction), NoPrice = NoPriceOf(lane), NoPriceTip = NoPriceTipOf(lane) };
    }

    /// <summary>M3-09: M3-27's sentence per model with no price, one per line; null when every model is priced.</summary>
    private static string? NoPriceOf(LaneView lane) =>
        lane.Unpriced.Count == 0 ? null : string.Join(Environment.NewLine, SpendText.NoPricePlain(lane.Unpriced));

    private static string? NoPriceTipOf(LaneView lane) =>
        lane.Unpriced.Count == 0 ? null : string.Join(Environment.NewLine, SpendText.NoPricePlain(lane.Unpriced).Concat(lane.Unpriced.Select(SpendText.NoPrice)));

    /// <summary>
    /// The active feature's state in one or two words: "Building" while the run lock is held (main/Settings), "Waiting for
    /// you" (frame 2), "Stuck" (frame 5), "Stopped" when no run is live and nothing waits.
    /// </summary>
    public static string StateWord(LaneView lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        return lane.Running?.Kind switch
        {
            RunningKind.Running => ShellText.Building,
            RunningKind.Blocked => BoardText.Stuck,
            RunningKind.WaitingForYou => BoardText.WaitingForYou,
            _ => ShellText.Stopped,
        };
    }
}

public enum NeedsYouTone
{
    Plain,
    Attention,
    Error,
}

/// <summary>The navigation's Needs-you card (frame 2, S1, S5, S7) and its count (the Board item's badge, S9's rail badge).</summary>
public sealed record NeedsYouSummary(NeedsYouTone Tone, string Text, int Count)
{
    public static readonly NeedsYouSummary Nothing = new(NeedsYouTone.Plain, ShellText.NothingWaits, 0);

    public string AutomationName => Count switch
    {
        0 => ShellText.NeedsYou + ", " + Text,
        1 => ShellText.NeedsYou + ", 1 item: " + Text,
        _ => ShellText.NeedsYou + ", " + Count.ToString(CultureInfo.InvariantCulture) + " items: " + Text,
    };

    /// <summary>
    /// The card and the badge. With <paramref name="items"/> (the shell's one list, <see cref="NeedsYouViewModel.Items"/>) the
    /// count, the line and the rows are the same list, so they cannot differ (review round 1); without, the snapshot's own list.
    /// </summary>
    public static NeedsYouSummary For(ProjectView? project, IReadOnlyList<WaitItem>? items = null)
    {
        if (project is null)
            return Nothing;
        if (project.Phase == ProjectPhase.Opening)
            return new(NeedsYouTone.Plain, ShellText.Checking, 0);
        if (project.Snapshot is not { } snapshot)
            return new(NeedsYouTone.Error, ShellText.CantBeRead(project.Name), 0);
        if (items is not null)
        {
            if (items is [var head, ..])
                return new(NeedsYouTone.Attention, head.Nav, items.Count);
            return project.StateProblem is { } unreadable ? new(NeedsYouTone.Error, ShellText.FeatureCantBeRead, 0) : Nothing;
        }
        // M3-28: a command waiting in the app's broker is live only (not on disk until the run ends): counted here, so a run
        // that waits for an answer is never silent (M3-10 draws its panel).
        if (project.Run.Approvals > 0 && snapshot.Active is { } waiting)
            return new(NeedsYouTone.Attention, Describe(new NeedsYouItem(waiting.SpecId, null, NeedsYouKind.PendingApproval, string.Empty), waiting.Title),
                snapshot.NeedsYou.Count + project.Run.Approvals);
        // M3-10: the first item of the Needs you page's order (the longest wait first).
        if (NeedsYouList.Build(snapshot, []) is [var first, ..])
            return new(NeedsYouTone.Attention, first.Nav, snapshot.NeedsYou.Count);
        return project.StateProblem is { } problem
            ? new(NeedsYouTone.Error, ShellText.FeatureCantBeRead, 0)
            : Nothing;
    }

    /// <summary>
    /// "Run a command? · Export invoices as CSV" (frame 2), "A task is stuck · Export invoices as CSV" (frame 5), "Set up
    /// your computer" (gap1 HostSetupCopy). The feature is named by its title, never its number (Simple first); the
    /// kinds no frame draws use the plain words below until M3-10 draws them.
    /// </summary>
    public static string Describe(NeedsYouItem item, string feature)
    {
        ArgumentNullException.ThrowIfNull(item);
        var what = item.Kind switch
        {
            NeedsYouKind.PendingApproval => NeedsYouText.NavCommand,
            NeedsYouKind.HostSetup => "Set up your computer",
            NeedsYouKind.NeedsScope => NeedsYouText.NavFiles,
            NeedsYouKind.Question => NeedsYouText.NavQuestion,
            NeedsYouKind.ExternalEdit => "Files changed outside",
            NeedsYouKind.Budget => NeedsYouText.NavLimit,
            NeedsYouKind.WeakenedChecks => NeedsYouText.NavChecks,
            _ => NeedsYouText.NavStuck,
        };
        return what + " · " + feature;
    }

    /// <summary>A feature's title from the snapshot (the lane, then the line); its id only when neither names it.</summary>
    public static string FeatureTitle(ProjectSnapshot snapshot, string specId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Active is { } lane && lane.SpecId == specId)
            return lane.Title;
        return snapshot.Parked.FirstOrDefault(p => p.Lane.SpecId == specId)?.Lane.Title // M3-24: a feature that stopped on its own
            ?? snapshot.Queue.FirstOrDefault(q => q.SpecId == specId)?.Title ?? specId;
    }
}

/// <summary>The Board page's header line: "invoicer · 1 being built · 2 in line · 1 needs you" (frames 2 and 5, S4-S7).</summary>
public static class BoardHeader
{
    /// <param name="needsYou">The shell's Needs-you count (the badge's); null: the snapshot's plus the run's live approvals.</param>
    public static string Subtitle(ProjectView project, int? needsYou = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.Phase == ProjectPhase.Opening)
            return ShellText.Join([project.Name, "reading the project…"]);
        if (project.Snapshot is not { } s)
            return ShellText.Join([project.Name, ShellText.CantBeRead(project.Name)]);
        if (!s.HasDeliveryFolder)
            return ShellText.Join([project.Name, "no feature yet"]);
        var parts = new List<string> { project.Name };
        if (s.Paused)
            parts.Add(BoardText.HeaderPaused); // M3-24 (gap3/Paused): in place of "1 being built"
        else if (s.Active is { FinalCheckRunning: true })
            parts.Add(BoardText.HeaderFinalCheck); // M3-22h: "Robot dog shop · final check running"
        else if (s.Active is { FinalPassed: true, Running.Kind: RunningKind.Running })
            parts.Add(BoardText.HeaderAdding);
        else if (s.Active is not null)
            parts.Add("1 being built"); // frame 5 says it of a stuck feature too
        if (s.Parked.Count > 0)
            parts.Add(AutonomyText.StoppedCount(s.Parked.Count)); // M3-24 (gap3/Parked)
        var unreadable = s.Problems.Select(p => p.SpecId).Distinct(StringComparer.Ordinal).Count();
        if (unreadable > 0)
            parts.Add(unreadable == 1 ? "1 feature can't be read" : $"{unreadable.ToString(CultureInfo.InvariantCulture)} features can't be read");
        if (s.Active is null && unreadable == 0 && !s.Paused && s.Parked.Count == 0)
            parts.Add("no active feature");
        if (s.Queue.Count > 0)
            parts.Add(s.Queue.Count.ToString(CultureInfo.InvariantCulture) + " in line");
        // M3-10: the same count as the navigation's badge, a command waiting in the hosted run included.
        var needs = needsYou ?? s.NeedsYou.Count + project.Run.Approvals;
        if (needs > 0)
            parts.Add(RecentProjectRow.NeedsYouCount(needs));
        return ShellText.Join(parts);
    }
}

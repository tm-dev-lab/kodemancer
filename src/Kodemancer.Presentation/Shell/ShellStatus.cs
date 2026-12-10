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
}

public enum ChipKind
{
    Hidden,
    Plain,
    Spinner,
    Live,
    Error,
}

/// <summary>The title bar's status chip (frame 2 and S4, S5, S7): text, the spend against the cap, a bar.</summary>
public sealed record TitleChip(ChipKind Kind, string Text, string? Spend, double? Fraction)
{
    public static readonly TitleChip None = new(ChipKind.Hidden, string.Empty, null, null);

    /// <summary>What Narrator reads (a polite live region).</summary>
    public string AutomationName => Spend is null ? Text : Text + ", " + Spend;

    public static TitleChip For(ProjectView? project)
    {
        if (project is null)
            return None;
        if (project.Phase == ProjectPhase.Opening)
            return new(ChipKind.Spinner, ShellText.Opening(project.Name), null, null);
        if (project.Snapshot is not { } snapshot)
            return new(ChipKind.Error, ShellText.CantBeRead(project.Name), null, null);
        if (snapshot.Active is { } lane)
        {
            var spend = lane.Spend.CapUsd is { } cap
                ? ShellText.Usd(lane.Spend.Usd) + " / " + ShellText.Usd(cap)
                : ShellText.Usd(lane.Spend.Usd);
            var fraction = lane.Spend.Fraction is { } f ? Math.Clamp(f, 0, 1) : (double?)null;
            return new(ChipKind.Live, lane.SpecId + " " + StateWord(lane), spend, fraction);
        }
        return project.StateProblem is { } problem
            ? new(ChipKind.Error, ShellText.CantBeRead(problem.SpecId), null, null)
            : new(ChipKind.Plain, ShellText.NoActiveFeature, null, null);
    }

    /// <summary>"live" while the run lock is held (frame 2), else what holds the feature (frame 5: "stuck").</summary>
    public static string StateWord(LaneView lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        return lane.Running?.Kind switch
        {
            RunningKind.Running => "live",
            RunningKind.Blocked => "stuck",
            RunningKind.WaitingForYou => "waiting for you",
            _ => "stopped",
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

    public static NeedsYouSummary For(ProjectView? project)
    {
        if (project is null)
            return Nothing;
        if (project.Phase == ProjectPhase.Opening)
            return new(NeedsYouTone.Plain, ShellText.Checking, 0);
        if (project.Snapshot is not { } snapshot)
            return new(NeedsYouTone.Error, ShellText.CantBeRead(project.Name), 0);
        if (snapshot.NeedsYou.Count > 0)
            return new(NeedsYouTone.Attention, Describe(snapshot.NeedsYou[0]), snapshot.NeedsYou.Count);
        return project.StateProblem is { } problem
            ? new(NeedsYouTone.Error, ShellText.CantBeRead(problem.SpecId), 0)
            : Nothing;
    }

    /// <summary>
    /// "Approve a command · 012" (frame 2), "Stuck task · 012" (frame 5). The other kinds are not drawn yet (M3-10 and
    /// M3-00b draw them); until then they use the plain words below.
    /// </summary>
    public static string Describe(NeedsYouItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var what = item.Kind switch
        {
            NeedsYouKind.PendingApproval => "Approve a command",
            NeedsYouKind.HostSetup => "Host setup",
            NeedsYouKind.NeedsScope => "Scope change",
            NeedsYouKind.Question => "A question",
            NeedsYouKind.ExternalEdit => "Files changed outside",
            NeedsYouKind.Acceptance => "Accept and deliver",
            NeedsYouKind.Budget => "Spending limit reached",
            NeedsYouKind.WeakenedChecks => "Weakened checks",
            null when item.Code == RunnerCodes.FinalFixProposed => "Final fix",
            _ => "Stuck task",
        };
        return what + " · " + item.SpecId;
    }
}

/// <summary>The Board page's header line: "invoicer · 1 active feature · 2 in line · 1 needs you" (frames 2, 5, S4-S7).</summary>
public static class BoardHeader
{
    public static string Subtitle(ProjectView project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.Phase == ProjectPhase.Opening)
            return ShellText.Join([project.Name, "reading the project…"]);
        if (project.Snapshot is not { } s)
            return ShellText.Join([project.Name, ShellText.CantBeRead(project.Name)]);
        if (!s.HasDeliveryFolder)
            return ShellText.Join([project.Name, "no feature yet"]);
        var parts = new List<string> { project.Name };
        if (s.Active is { } lane)
            parts.Add(lane.Running?.Kind == RunningKind.Blocked ? "1 active feature (stuck)" : "1 active feature");
        var unreadable = s.Problems.Select(p => p.SpecId).Distinct(StringComparer.Ordinal).Count();
        if (unreadable > 0)
            parts.Add(unreadable == 1 ? "1 feature can't be read" : $"{unreadable.ToString(CultureInfo.InvariantCulture)} features can't be read");
        if (s.Active is null && unreadable == 0)
            parts.Add("no active feature");
        if (s.Queue.Count > 0)
            parts.Add(s.Queue.Count.ToString(CultureInfo.InvariantCulture) + " in line");
        if (s.NeedsYou.Count > 0)
            parts.Add(RecentProjectRow.NeedsYouCount(s.NeedsYou.Count));
        return ShellText.Join(parts);
    }
}

using System.Globalization;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>M3-10: what a Needs-you item asks for, which decides its panel.</summary>
public enum WaitKind
{
    /// <summary>A command waits in the hosted run's broker (live; answering resumes it at once).</summary>
    Command,

    /// <summary>A change to a protected file waits in the broker: once or not at all (M1-20, market audit Q7).</summary>
    ProtectedFile,

    /// <summary>A BLOCKED task: the stuck panel with the runner's options (Q12).</summary>
    Stuck,

    Budget,
    Scope,
    Question,
    WeakenedChecks,

    /// <summary>A host-setup step (M3-11 draws its page).</summary>
    HostSetup,

    /// <summary>M3-13 review round 2: a finished feature kept off its base branch (its final check did not prove it, or could not run).</summary>
    Held,

    /// <summary>M3-38: a finished feature waits for the person's name and email (the form opens from here).</summary>
    Identity,

    /// <summary>M3-39: a finished feature waits for the person's answer about a file both they and the AI changed (every mode).</summary>
    SameFile,

    /// <summary>Any other wait (an external edit, a delivery waiting for an OK, a command parked by a run that ended, a final fix).</summary>
    Other,
}

/// <summary>
/// M3-10: one thing that waits for the human, from the hosted run's broker or the files. <see cref="Key"/> is stable across
/// reloads (the request id, or feature, task and code), so a new item is told from one already shown.
/// </summary>
/// <param name="Feature">The feature's title (never its number; Simple first).</param>
/// <param name="Title">The one plain sentence (the row and the panel's heading).</param>
/// <param name="Nav">The navigation card's line, "Run a command? · Export invoices as CSV".</param>
/// <param name="Since">When the wait began; null when nothing recorded it (a block).</param>
/// <param name="PausedHere">The run is live and waits on this item ("work is paused here").</param>
public sealed record WaitItem(string Key, WaitKind Kind, string SpecId, string Feature, string? TaskId, string Title, string Nav, DateTimeOffset? Since, bool PausedHere)
{
    /// <summary>The live request, for <see cref="WaitKind.Command"/> and <see cref="WaitKind.ProtectedFile"/>.</summary>
    public LiveApproval? Approval { get; init; }

    /// <summary>The waiting or stuck task as the files have it.</summary>
    public NeedsYouItem? Item { get; init; }

    /// <summary>The feature's lane (active or stopped), for the budget panel's figures.</summary>
    public LaneView? Lane { get; init; }

    /// <summary>The item belongs to the feature on the Board's lane, so its panel opens under the lane too.</summary>
    public bool OnLane { get; init; }
}

/// <summary>A feature whose planner waits for answers: listed under the items with "Answer", never counted (owner, M3-00b).</summary>
public sealed record PlanQuestionsRow(string SpecId, string Title, string Text);

/// <summary>
/// M3-10: the one ordered list of waiting items the navigation card, its count, the Board's header and the Needs you page read:
/// live broker approvals and the files' NEEDS_YOU and BLOCKED tasks and final fixes. "Paused work first, then the longest
/// wait" (gap1/NeedsYou): live approvals, oldest first; then the rest by when they began, oldest first; those without a
/// time last, in spec then task order. Planner questions are listed apart and never counted.
/// </summary>
public static class NeedsYouList
{
    public static IReadOnlyList<WaitItem> Build(ProjectSnapshot? snapshot, IReadOnlyList<LiveApproval> approvals)
    {
        ArgumentNullException.ThrowIfNull(approvals);
        if (snapshot is null)
            return [];
        var live = approvals.OrderBy(a => a.Since).Select(a => Live(snapshot, a));
        var files = snapshot.NeedsYou.Select((item, i) => (Item: FromFiles(snapshot, item), Index: i))
            .OrderBy(x => x.Item.Since is null ? 1 : 0).ThenBy(x => x.Item.Since).ThenBy(x => x.Index).Select(x => x.Item);
        return [.. live, .. files];
    }

    /// <summary>The features whose planner waits for answers (frame 2's "2 questions from the planner").</summary>
    public static IReadOnlyList<PlanQuestionsRow> Questions(ProjectSnapshot? snapshot) => snapshot is null ? [] :
        snapshot.Queue.Where(q => q.PlannerQuestions > 0)
            .Select(q => new PlanQuestionsRow(q.SpecId, q.Title, NeedsYouText.PlanQuestions(q.PlannerQuestions))).ToList();

    private static WaitItem Live(ProjectSnapshot snapshot, LiveApproval approval)
    {
        var spec = approval.SpecId ?? snapshot.Active?.SpecId ?? string.Empty;
        var feature = spec.Length == 0 ? string.Empty : NeedsYouSummary.FeatureTitle(snapshot, spec);
        var file = approval.Request.IsFileWrite;
        return new WaitItem("cmd:" + approval.Request.RequestId, file ? WaitKind.ProtectedFile : WaitKind.Command, spec, feature, approval.Request.TaskId,
            file ? NeedsYouText.ChangeProtectedFile : NeedsYouText.RunCommand, Nav(file ? NeedsYouText.NavFiles : NeedsYouText.NavCommand, feature),
            approval.Since, PausedHere: true)
        {
            Approval = approval,
            Lane = LaneOf(snapshot, spec),
            OnLane = snapshot.Active?.SpecId == spec,
        };
    }

    private static WaitItem FromFiles(ProjectSnapshot snapshot, NeedsYouItem item)
    {
        var facts = item.Facts;
        // A held feature is completed, so it is on no lane, queue or parked list: its title travels in its facts.
        var feature = (IsHeld(item) || IsIdentity(item) || IsSameFile(item)) && facts is not null ? facts.TaskTitle : NeedsYouSummary.FeatureTitle(snapshot, item.SpecId);
        var lane = LaneOf(snapshot, item.SpecId);
        var (kind, title, nav) = item.Kind switch
        {
            NeedsYouKind.Budget => (WaitKind.Budget, NeedsYouText.StoppedByLimit(Limit(lane), list: true), NeedsYouText.NavLimit),
            NeedsYouKind.NeedsScope => (WaitKind.Scope, NeedsYouText.OutsidePlan(AskedFiles(facts).Count), NeedsYouText.NavFiles),
            NeedsYouKind.Question => (WaitKind.Question, NeedsYouText.HasQuestion, NeedsYouText.NavQuestion),
            NeedsYouKind.WeakenedChecks => (WaitKind.WeakenedChecks, NeedsYouText.WeakenedChecks, NeedsYouText.NavChecks),
            NeedsYouKind.HostSetup => (WaitKind.HostSetup, NeedsYouText.SetUpComputer, "Set up your computer"),
            NeedsYouKind.PendingApproval => (WaitKind.Other, NeedsYouText.RunCommand, NeedsYouText.NavCommand),
            NeedsYouKind.ExternalEdit => (WaitKind.Other, NeedsYouText.FilesChangedOutside, "Files changed outside"),
            null when IsIdentity(item) => (WaitKind.Identity, IdentityText.NeedsYouTitle, IdentityText.NeedsYouTitle),
            null when IsSameFile(item) => (WaitKind.SameFile, Finish.SameFileText.NeedsYouTitle, Finish.SameFileText.NeedsYouNav(facts?.SameFiles ?? [])), // M3-39
            null when IsHeld(item) && facts?.Hold is { } hold => (WaitKind.Held, Finish.FinishText.HoldRow(hold), Finish.FinishText.HoldNav(hold)), // M3-33
            null when IsHeld(item) =>
                (WaitKind.Held, NeedsYouText.Held(facts?.BaseBranch ?? "main"), NeedsYouText.NavHeld),
            _ => (WaitKind.Stuck, NeedsYouText.Stuck(Rejected(facts)), NeedsYouText.NavStuck),
        };
        var key = "wait:" + item.SpecId + "/" + (item.TaskId ?? string.Empty) + "/" + item.Code;
        // M3-34 review F-01: a new scope request is a new panel (its files and count), never the cached one of an earlier request.
        if (kind == WaitKind.Scope && facts?.Since is { } asked)
            key += "@" + asked.UtcTicks.ToString(CultureInfo.InvariantCulture);
        // M3-38 (G1): the name and email belong to this computer, not to the feature.
        // M3-39 (gap3/SameFile 1): "Same file changed · README.md" names the file, not the feature.
        var navLine = kind == WaitKind.Identity ? IdentityText.NeedsYouNav : kind == WaitKind.SameFile ? nav : Nav(nav, feature);
        return new WaitItem(key, kind, item.SpecId, feature, item.TaskId ?? facts?.FixTaskId, title, navLine, facts?.Since, PausedHere: false)
        {
            Item = item,
            Lane = lane,
            OnLane = snapshot.Active?.SpecId == item.SpecId,
        };
    }

    private static bool IsIdentity(NeedsYouItem item) => item.Kind is null && item.Code == HandoffCodes.IdentityMissing;

    private static bool IsSameFile(NeedsYouItem item) => item.Kind is null && item.Code == HandoffCodes.SameFile;

    private static bool IsHeld(NeedsYouItem item) => item.Kind is null && item.Code is HandoffCodes.HeldNotProven or HandoffCodes.HeldNotChecked;

    /// <summary>"Run a command? · Export invoices as CSV".</summary>
    private static string Nav(string what, string feature) => feature.Length == 0 ? what : what + " · " + feature;

    /// <summary>Rejections, when the block is the rejection limit (DLV-070); else 0 (the panel says it cannot go on).</summary>
    public static int Rejected(WaitFacts? facts) => facts is { BlockCode: RunnerCodes.Rejections or null, Rejections: > 0 } ? facts.Rejections : 0;

    /// <summary>The spending limit shown on the feature's lane ("$15.00"), when one is set.</summary>
    public static string? Limit(LaneView? lane) => lane?.Spend.CapUsd is { } cap ? ShellText.Usd(cap) : null;

    /// <summary>
    /// The paths of a scope request, from the executor's detail <c>"a.md, b.md: why"</c> (ExecutorSession, Q9). The reason
    /// follows the first ": " after the list; a detail in another shape gives no paths.
    /// </summary>
    public static IReadOnlyList<string> ScopeFiles(string? detail)
    {
        if (detail is null)
            return [];
        var colon = detail.IndexOf(": ", StringComparison.Ordinal);
        if (colon < 0)
            return [];
        return detail[..colon].Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    /// <summary>M3-34: the files a scope request names: the engine's own list, else the ones its detail names.</summary>
    public static IReadOnlyList<string> AskedFiles(WaitFacts? facts) => facts is { ScopeAsked.Count: > 0 } ? facts.ScopeAsked : ScopeFiles(facts?.Detail);

    /// <summary>The reason of a scope request (the text after the paths), or null.</summary>
    public static string? ScopeReason(string? detail)
    {
        var colon = detail?.IndexOf(": ", StringComparison.Ordinal) ?? -1;
        return colon < 0 ? null : detail![(colon + 2)..].Trim();
    }

    private static LaneView? LaneOf(ProjectSnapshot snapshot, string specId) =>
        snapshot.Active is { } lane && lane.SpecId == specId ? lane : snapshot.Parked.FirstOrDefault(p => p.Lane.SpecId == specId)?.Lane;

    /// <summary>The count's words for the Board header ("1 needs you") over the whole list.</summary>
    public static string Count(int count) => count.ToString(CultureInfo.InvariantCulture) + " needs you";
}

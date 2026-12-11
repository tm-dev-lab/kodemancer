using Kodemancer.Core.Delivery;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Presentation.Settings;

namespace Kodemancer.Presentation.Finish;

/// <summary>Where the delivery stands (main/Handoff and gap2/StatesB's column 8).</summary>
public enum DeliveryStage
{
    /// <summary>The feature is not finished: "Not delivered yet".</summary>
    NotYet,

    /// <summary>Finished, the hand-off not saved yet: "Putting the feature on main" with its three steps.</summary>
    Putting,

    /// <summary>The user's branch points at the finished work.</summary>
    Delivered,

    /// <summary>The user's branch was left as it was: the reason, the files, Check again, Open folder, the command behind details.</summary>
    LeftAsIs,

    /// <summary>
    /// M3-13: the final check did not prove the feature (or could not run), so the user's branch was not changed (gap2/StatesB):
    /// the reason, Open folder and the command behind details; no Check again (nothing stands in the way to clear).
    /// </summary>
    Held,

    /// <summary>
    /// M3-39 (gap3/SameFile): finished and proven, but the person changed a file the AI changed too: the question waits for their
    /// answer (every mode), or the answer is being applied. Nothing was moved.
    /// </summary>
    SameFile,
}

/// <summary>One of the four tiles: "6 of 6" over "tasks finished".</summary>
public sealed record Tile(string Value, string Caption)
{
    public string AutomationName => Value + " " + Caption;
}

/// <summary>One delivered task: its title and spend ("$0.92"; none when unknown); its SHA behind details.</summary>
/// <param name="Note">M3-33: a fix task that finished while the feature stays on hold: "finished, but the goal is still not met".</param>
public sealed record DeliveredRow(string Title, string? Usd, bool Delivered, string AutomationName, string Note = "")
{
    public bool HasNote => Note.Length > 0;
}

/// <summary>"T01 · 3f2a9c1 · Turn each invoice into a CSV row" behind "Show details · commits and branches".</summary>
public sealed record CommitRow(string TaskId, string Sha, string Title);

/// <summary>The page as drawn: every word is <see cref="FinishText"/>'s or <see cref="HandoffText"/>'s.</summary>
/// <param name="Unpriced">M3-27's "No price found for … ; spend shows as $0" lines (never a silent $0).</param>
/// <param name="Command">The command to run instead, verbatim (Copy copies exactly this); null when none can be given safely.</param>
public sealed record DeliveryPage(
    DeliveryStage Stage,
    string Crumb,
    string Headline,
    bool Proven,
    string Lede,
    IReadOnlyList<Tile> Tiles,
    IReadOnlyList<DeliveredRow> Rows,
    IReadOnlyList<string> Unpriced,
    IReadOnlyList<CommitRow> Commits,
    string BranchLine,
    string AdvancedLine,
    HandoffReason? Reason,
    IReadOnlyList<string> Files,
    string? Command,
    string? RunIn,
    string Code,
    string Title,
    string Body)
{
    /// <summary>The fallback card shows: the branch was left as it was (M3-33: a held feature has its own panel, <see cref="Hold"/>).</summary>
    public bool IsLeftAsIs => Stage == DeliveryStage.LeftAsIs;

    /// <summary>
    /// Check again helps when something stood in the way, and (review round 2) when the final check could not run: then it runs
    /// that check once more. A feature the check did not prove stays held.
    /// </summary>
    public bool CanCheckAgain => Stage == DeliveryStage.LeftAsIs || CanCheckFinalAgain;

    /// <summary>Held because the final check could not run: Check again runs the final check once more (through the app's run).</summary>
    public bool CanCheckFinalAgain => Stage == DeliveryStage.Held && HeldNotChecked && !Running;

    /// <summary>
    /// M3-36: the person's project moved on (or went another way) while the feature was built, and the feature has a final check.
    /// Check again decides the hand-off again first; still moved on, it runs the feature once more, which brings the project's new
    /// work into it, checks it again and adds it only if that passes.
    /// </summary>
    public bool CanCatchUp => Stage == DeliveryStage.LeftAsIs && !Running && BaseMovedOn && !NoFinalCheck;

    /// <summary>The hand-off stopped because the project moved on (<c>base_moved</c>) or went another way (<c>not_fast_forward</c>).</summary>
    public bool BaseMovedOn { get; init; }

    public bool HeldNotChecked { get; init; }

    /// <summary>The feature's run is live (Check again's own run, among others): nothing to start meanwhile.</summary>
    public bool Running { get; init; }

    public bool HasCommand => Command is not null;

    public bool HasUnpriced => Unpriced.Count > 0;

    /// <summary>M3-35 review F2: M3-27's sentence per model ("No price found for m on c; …"), behind Show details.</summary>
    public IReadOnlyList<string> UnpricedDetails { get; init; } = [];

    /// <summary>M3-13 review F-05: finished with no final check (no overall goals, or none ran): no "See the final check" link.</summary>
    public bool NoFinalCheck { get; init; }

    /// <summary>M3-38 (gap3/GitName): the finished work waits for the person's name and email; nothing was moved.</summary>
    public bool WaitingForIdentity { get; init; }

    /// <summary>G1's three tiles (tasks, goals, spend): the "left to do" tile is not drawn there.</summary>
    public IReadOnlyList<Tile> IdentityTiles => Tiles.Where(t => t.Caption != FinishText.LeftToDo).ToList();

    /// <summary>The Putting card's "Moving &lt;branch&gt; forward" step.</summary>
    public string MovingStep { get; init; } = string.Empty;

    /// <summary>
    /// M3-33 (gap3/HeldPlanFix 1 and 5): the feature is on hold: the "On hold" badge, no success icon, no Proven badge, no Open the
    /// report on the feature's card (the held panel has it beside Plan the fix), and the held panel in place of the fallback card.
    /// </summary>
    public HoldPanel? Hold { get; init; }

    public bool IsHeld => Hold is not null;

    /// <summary>M3-39: the same-file question (asked, or its answer being applied); null on any other page.</summary>
    public SameFileCard? SameFile { get; init; }

    public bool IsSameFile => SameFile is not null;

    /// <summary>The question waits for the person: "Waiting for you" on the feature's card.</summary>
    public bool SameFileAsked => SameFile is { Asked: true };

    /// <summary>The answer is being applied: "Delivering" on the feature's card, and the steps.</summary>
    public bool SameFileApplying => SameFile is { Asked: false };

    /// <summary>The answer is saved but no run applies it now (refused, or stopped): "Go on" starts it.</summary>
    public bool CanGoOn => SameFileApplying && !Running;

    /// <summary>The feature card's badge while the question is open.</summary>
    public string SameFileBadge => SameFile is null ? string.Empty : SameFile.Asked ? SameFileText.WaitingForYou : SameFileText.Delivering;

    /// <summary>The tiles on the feature's card: no "left to do" while it waits for the person's name or answer (G1, SameFile 1).</summary>
    public IReadOnlyList<Tile> CardTiles => WaitingForIdentity || IsSameFile ? IdentityTiles : Tiles;

    /// <summary>M3-39 (frame 6): the versions the person did not keep, each with Restore.</summary>
    public IReadOnlyList<BackupLine> Restores { get; init; } = [];

    public bool HasRestores => Restores.Count > 0;
}

/// <summary>M3-13: the Delivery page from the facts. Pure; the hand-off's detail text (which may suggest a stash) never reaches it.</summary>
public static class DeliveryDisplay
{
    public static DeliveryPage Page(FinishFacts facts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var branch = FinalJudgement.Branch(facts);
        var handoff = facts.Handoff;
        var stage = !facts.IsCompleted ? DeliveryStage.NotYet
            : handoff is null ? DeliveryStage.Putting
            : handoff.IsDelivered ? DeliveryStage.Delivered
            : handoff.IsHeld ? DeliveryStage.Held
            : handoff.IsSameFile && facts.SameFile is not null ? DeliveryStage.SameFile // M3-39: the person's answer first, in every mode
            : handoff.IsWaitingForIdentity ? DeliveryStage.Putting // M3-38: waiting for the name and email, nothing in the way
            : DeliveryStage.LeftAsIs;
        var at = handoff?.At ?? facts.Final?.At;
        var crumb = at is { } when ? FinishText.FinishedAt(facts.Title, when.ToLocalTime()) : facts.Title;
        var headline = stage switch
        {
            DeliveryStage.Delivered => FinishText.InYourProject(facts.Title),
            DeliveryStage.Held => FinishText.IsOnHold(facts.Title),
            DeliveryStage.SameFile => SameFileText.IsReady(facts.Title),
            _ => FinishText.IsFinished(facts.Title),
        };
        // M3-35 (B19): the push sentence lives only in the report. M3-33: a held feature's lede is its plain reason.
        var lede = stage switch
        {
            // M3-39 (frame 6): what was done with the answer comes first.
            DeliveryStage.Delivered when facts.SameFile?.State is { Stage: Core.Delivery.Runner.SameFileStage.Delivered } q => SameFileText.DeliveredLede(q, !facts.NoFinalCheck),
            DeliveryStage.Delivered when handoff!.Code == Core.Delivery.Runner.HandoffCodes.AdvancedCheckout => FinishText.FolderUpdated,
            DeliveryStage.Held when facts.Hold is { } held => FinishText.HoldLede(held),
            DeliveryStage.SameFile => facts.SameFile?.State is { Stage: not Core.Delivery.Runner.SameFileStage.Asked } q ? SameFileText.DeliveringBody(q, facts.Final is not null) : SameFileText.Waiting(facts.Final is not null),
            _ => string.Empty,
        };
        if (facts.NoFinalCheck && stage is DeliveryStage.Delivered or DeliveryStage.LeftAsIs or DeliveryStage.Held)
            lede = (FinishText.NoCheckLede(facts.Goals.Count == 0) + " " + lede).TrimEnd();
        // M3-33: a held feature shows no command, no folder and no code: Plan the fix replaces "do it yourself".
        var left = stage == DeliveryStage.LeftAsIs;
        var hold = stage == DeliveryStage.Held ? facts.Hold : null;
        var reason = left ? HandoffText.Reason(handoff!, branch, catchUp: !facts.NoFinalCheck) : null;
        var integration = WorktreeLayout.IntegrationBranch(facts.SpecId);
        var (title, body) = stage switch
        {
            DeliveryStage.NotYet => (FinishText.NotDeliveredYet, FinishText.NotDeliveredYetBody),
            DeliveryStage.Putting when handoff is { IsWaitingForIdentity: true } => (FinishText.PuttingIntoProject(facts.Title), FinishText.CheckedNothingPushed),
            DeliveryStage.Putting => (FinishText.PuttingInProject, FinishText.InProgress),
            _ => (string.Empty, string.Empty),
        };
        return new DeliveryPage(stage, crumb, headline, stage == DeliveryStage.Delivered && AllMet(facts), lede, Tiles(facts),
            Rows(facts), Unpriced(facts), facts.Tasks.Where(t => t.Commit is not null).Select(t => new CommitRow(t.TaskId, FinishText.Sha(t.Commit!), t.Title)).ToList(),
            FinishText.WorkOnBranch(integration),
            stage == DeliveryStage.Delivered && handoff!.Tip is { } tip ? FinishText.MainAdvanced(branch, tip, facts.BaseSha) : string.Empty,
            reason, stage == DeliveryStage.LeftAsIs ? handoff!.InTheWay : [], left ? handoff!.Command : null,
            left ? handoff!.RunIn : null, left && handoff is { IsWaitingForIdentity: false } ? FinishText.Code(handoff.Code) : string.Empty,
            title, body) {
            MovingStep = FinishText.StepMoving,
            UnpricedDetails = UnpricedDetailsOf(facts),
            NoFinalCheck = facts.NoFinalCheck,
            HeldNotChecked = handoff?.Code == Core.Delivery.Runner.HandoffCodes.HeldNotChecked,
            BaseMovedOn = handoff?.Code is Core.Delivery.Runner.HandoffCodes.BaseMoved or Core.Delivery.Runner.HandoffCodes.NotFastForward,
            Running = facts.Running,
            WaitingForIdentity = handoff is { IsWaitingForIdentity: true },
            Hold = hold is null ? null : HoldDisplay.Panel(hold, HoldPlace.Delivery, facts.Title),
            SameFile = stage == DeliveryStage.SameFile ? SameFileDisplay.Card(facts.SameFile, facts.Backups, facts.Final, facts.Autonomous) : null,
            Restores = stage == DeliveryStage.Delivered ? SameFileDisplay.Restores(facts.SameFile?.State, facts.Backups, handoff?.Tip) : [],
        };
    }

    /// <summary>Every goal met: the final check passed (or its fix did) with nothing missing.</summary>
    public static bool AllMet(FinishFacts facts) =>
        facts.Final is { Status: FinalVerificationStatus.Passed } f && f.Unmet.Count == 0 && f.Pending.Count == 0;

    public static IReadOnlyList<Tile> Tiles(FinishFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var goals = facts.Goals.Count;
        // F-05: no final check (no overall goals, or none ran): no goals tile, no "n of n", the goals are not counted as left.
        if (NoGoalsTile(facts))
        {
            return
            [
                new(FinishText.OfTotal(facts.DeliveredCount, facts.Tasks.Count), FinishText.TasksFinished),
                Spend(facts),
                new(LeftWord(facts.Tasks.Count - facts.DeliveredCount), FinishText.LeftToDo),
            ];
        }
        // F-01: goals never judged (a test failed first, the check could not run) are not counted as met, and get no count.
        var unjudged = facts.Final is null || FinalJudgement.Unjudged(facts);
        var met = unjudged ? 0 : goals - facts.Goals.Count(g => !Met(facts.Final!, g));
        var left = facts.Tasks.Count - facts.DeliveredCount + (goals - met);
        var leftTile = facts.Hold is { } hold && facts.DeliveredCount == facts.Tasks.Count
            ? new Tile(FinishText.HoldLeft(hold), FinishText.LeftToDo) : new Tile(LeftWord(left), FinishText.LeftToDo);
        var goalsTile = !unjudged ? new Tile(FinishText.OfTotal(met, goals), FinishText.GoalsMet)
            : new Tile(FinishText.NotCheckedWord, facts.Final?.Status == FinalVerificationStatus.Unavailable ? FinishText.GoalsNotCheckedNoRun : FinishText.GoalsNotChecked);
        return
        [
            new(FinishText.OfTotal(facts.DeliveredCount, facts.Tasks.Count), FinishText.TasksFinished),
            facts.Final is null ? new(FinishText.OfTotal(0, goals), FinishText.GoalsMet) : goalsTile,
            Spend(facts),
            leftTile,
        ];
    }

    /// <summary>F-05: the goals tile is left out when no final check ran or none will (the plan has no overall goals).</summary>
    public static bool NoGoalsTile(FinishFacts facts) => facts.NoFinalCheck || (facts.Final is null && facts.Goals.Count == 0);

    private static Tile Spend(FinishFacts facts) =>
        facts.Usd is { } usd ? new(FinishText.Usd(usd), FinishText.SpentCaption(facts.CapUsd)) : new(FinishText.SpendUnknown, FinishText.SpendUnknownCaption);

    private static string LeftWord(int left) => left == 0 ? FinishText.Nothing : left.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A goal judged met: the saved judgement, else (files from before M3-13) not named in the unmet or unverified lines.</summary>
    private static bool Met(FinalVerificationState final, GlobalCriterion goal) =>
        final.Criteria.FirstOrDefault(c => c.Ref == goal.Ref) is { } judged
            ? judged.Status == FinalCriterionStatus.Met
            : !final.Unmet.Concat(final.Pending).Any(u => u.StartsWith(goal.Ref + ":", StringComparison.Ordinal));

    private static List<DeliveredRow> Rows(FinishFacts facts)
    {
        var hold = facts.Hold is { NotChecked: false } h ? h : null;
        var fixes = facts.FixTaskIds;
        return facts.Tasks.Select(t =>
        {
            var usd = t.Usd is { } u ? FinishText.Usd(u) : null;
            var note = hold is not null && t.IsDelivered && (t.IsFix || fixes.Contains(t.TaskId)) ? FinishText.FixRowNote(hold) : string.Empty;
            var name = string.Join(", ", new[] { t.Title, t.IsDelivered ? FinishText.DeliveredWord : FinishText.NotDeliveredWord, note.Length > 0 ? note : null, usd }.OfType<string>());
            return new DeliveredRow(t.Title, usd, t.IsDelivered, name, note);
        }).ToList();
    }

    /// <summary>M3-27's line wherever spend shows; M3-35: one plain line on the page (the models are named by <see cref="UnpricedDetailsOf"/>).</summary>
    public static IReadOnlyList<string> Unpriced(FinishFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return Shell.SpendText.NoPricePlain(facts.Unpriced);
    }

    /// <summary>M3-35 review F2: one sentence per model with no price, for Show details (Delivery, the report and its file).</summary>
    public static IReadOnlyList<string> UnpricedDetailsOf(FinishFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.Unpriced.Select(Shell.SpendText.NoPrice).ToList();
    }
}

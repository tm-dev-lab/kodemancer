using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-14: one feature's planning as read from disk: the planner's progress (<c>state/&lt;spec&gt;.planner.json</c>: request,
/// questions, answers with notes, changes asked), the plan the planner wrote (spec and task files) with the M2-05 checks,
/// whether it is already approved (delivery state exists), the planning spend (<c>spend.jsonl</c>, spec-level calls) and the
/// feature's own Autonomous consent. Data and codes only; the words are <see cref="ConversationText"/>'s.
/// </summary>
/// <param name="Phase">The planner's phase; null without planner progress (an approved plan, or a folder the planner did not write).</param>
/// <param name="Plan">The written plan and its check report; null while no <c>spec.md</c> exists.</param>
/// <param name="Problem">A file that could not be read (the coded error state); the rest is what could be read.</param>
public sealed record PlanSnapshot(
    string SpecId,
    string? Request,
    PlannerPhase? Phase,
    IReadOnlyList<PlanQuestion> Questions,
    IReadOnlyList<PlanAnswer> Answers,
    IReadOnlyList<string> Changes,
    WrittenPlan? Plan,
    bool Approved,
    decimal PlanningUsd,
    AutonomyConsent? Consent,
    PresentationError? Problem,
    decimal? SettingsCapUsd = null)
{
    /// <summary>The feature's name: the plan's title once written, else the request the planning started from.</summary>
    public string Title => Plan?.Spec.Title ?? Request ?? SpecId;

    public bool AwaitsAnswers => Phase == PlannerPhase.AwaitingAnswers && Answers.Count == 0;
}

/// <summary>The plan on disk: the spec, its tasks in delivery order (the checks' order, else by id) and the M2-05 report.</summary>
public sealed record WrittenPlan(SpecDocument Spec, IReadOnlyList<TaskDocument> Tasks, PlanReport Report)
{
    /// <summary>M3-22k: each skill the tasks use: its role, and whether the plan adds it, changes it or reuses the project's.</summary>
    public IReadOnlyList<PlannedSkill> Skills { get; init; } = [];
}

public static class PlanReader
{
    /// <summary>
    /// The feature's planning as on disk. <paramref name="settingsCapUsd"/> is Settings' "For each feature" limit (M3-15), the run
    /// cap the plan's limit line shows with the covering consent's (review F-01).
    /// </summary>
    public static PlanSnapshot Read(string root, string specId, decimal? settingsCapUsd = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        var paths = new DeliveryPaths(root);
        PresentationError? problem = null;
        void Note(string code, string detail) => problem ??= new PresentationError(code, detail);

        var planner = new PlannerStore(paths, specId).Load();
        if (!planner.IsSuccess)
            Note(planner.Error.Code, planner.Error.Detail);
        var progress = planner.IsSuccess ? planner.Value : null;
        var delivery = new StateStore(paths).Load(specId);
        if (!delivery.IsSuccess)
            Note(delivery.Error.Code, delivery.Error.Detail);
        var approved = delivery.IsSuccess && delivery.Value.State is not null;

        WrittenPlan? plan = null;
        if (File.Exists(paths.SpecFile(specId)) && !IsIdea(paths, specId))
        {
            var folder = SpecFolder.Load(paths, specId);
            if (folder.TryGetValue(out var f))
            {
                // M3-22k: the skills the plan adds, changes or reuses; once approved, only listed (the checks were the approval's).
                var skills = SkillPlan.Resolve(paths, specId, f.Tasks.Tasks, promote: !approved);
                var report = PlanCheck.Run(f.Spec, f.Tasks, IgnoredPaths.ForRepository(Path.GetDirectoryName(paths.Root)!));
                plan = new WrittenPlan(f.Spec, InOrder(f.Tasks.Tasks, report.Order), approved ? report : skills.AddTo(report)) { Skills = skills.Skills };
            }
            else
                Note(folder.Error.Code, folder.Error.Detail);
        }
        else if (progress is { Phase: PlannerPhase.Checked })
            Note(PlannerCodes.PlanMissing, $"the planner wrote a plan for `{specId}`, but its spec.md is gone");

        var spend = SpendLog.Read(paths.SpendFile(specId));
        var usd = spend.TryGetValue(out var s) ? s.Spec.Usd - s.PerTask.Values.Sum(t => t.Usd) : 0m; // spec-level calls: the planner's
        return new PlanSnapshot(specId, progress?.Request, progress?.Phase, progress?.Questions ?? [], progress?.Answers ?? [],
            progress?.Changes ?? [], plan, approved, usd, AutonomyConsents.Covering(paths, specId), problem, settingsCapUsd);
    }

    /// <summary>The checks' delivery order; when the plan has errors there is none, so by id (T01, T02...).</summary>
    public static IReadOnlyList<TaskDocument> InOrder(IReadOnlyList<TaskDocument> tasks, IReadOnlyList<string> order)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(order);
        return order.Count == tasks.Count
            ? order.Select(id => tasks.First(t => t.Id == id)).ToList()
            : tasks.OrderBy(t => t.Id, Comparer<string>.Create(PlanOrder.CompareIds)).ToList();
    }

    private static bool IsIdea(DeliveryPaths paths, string specId)
    {
        try
        {
            return SpecHeader.Parse(SharedRead.Text(paths.SpecFile(specId))).TryGetValue(out var h) && h.IsIdea;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // the folder read that follows reports it
        }
    }
}

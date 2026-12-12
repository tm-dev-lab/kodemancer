using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Shell;

/// <summary>A Done when goal: its number (1, 2, 3) and its text (Main).</summary>
public sealed record GoalRow(string Number, string Text);

/// <summary>
/// A task of the plan in delivery order (Main): number, title and when it starts; behind Show details, how hard it is, the
/// tests the app runs, the files it may change and its extra know-how (the brief's tier, proof command and skills).
/// </summary>
public sealed record PlanTaskRow(string TaskId, string Number, string Title, string After, string Difficulty, string Tests, string Files, string KnowHow)
{
    public bool HasKnowHow => KnowHow.Length > 0;

    /// <summary>M3-22d (gap4/SetupInPlan): "Proof: the cart test", the same words as the Board's card; null without a proof.</summary>
    public string? Proof { get; init; }

    /// <summary>The row's muted line: "After task 2 · Proof: the cart test".</summary>
    public string Line => Proof is null ? After : ShellText.Join([After, Proof]);

    /// <summary>What Narrator reads for the row: "Task 2, Let the server send the export, After task 1 · Proof: the cart test".</summary>
    public string Name => ConversationText.TaskRowName(Number, Title, Line);
}

/// <summary>A plan check result in one plain sentence; the code and the checker's words sit behind Show details.</summary>
public sealed record IssueRow(string Text, bool IsError, string Code, string Detail)
{
    public string CodeLine => ConversationText.CodeLine(Code, Detail);
}

/// <summary>The proposed feature pane (Main), as words.</summary>
public sealed record PlanPane(
    string Eyebrow,
    string Title,
    IReadOnlyList<GoalRow> Goals,
    IReadOnlyList<PlanTaskRow> Tasks,
    string Limit,
    string KnowHow,
    IReadOnlyList<IssueRow> Errors,
    IReadOnlyList<IssueRow> Warnings)
{
    public bool HasErrors => Errors.Count > 0;

    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>
    /// M3-22d (gap4/SetupInPlan): the project's setup commands, the distinct union of the tasks' in plan order (the final check runs
    /// the same union), for the "Prepare the project" row; empty when nothing is installed.
    /// </summary>
    public string Setup { get; init; } = string.Empty;

    public bool HasSetup => Setup.Length > 0;

    public string SetupName => ConversationText.PrepareName(Setup);

    /// <summary>M3-22i (gap5 PlanTryIt): the planner's "How to try it"; null for a plan written before M3-22i.</summary>
    public PlanTryIt? TryIt { get; init; }

    public bool HasTryIt => TryIt is not null;

    /// <summary>"Worth knowing before you approve", or "Worth knowing" once the plan is approved (gap4/SetupInPlan).</summary>
    public string WarningsTitle { get; init; } = ConversationText.WorthKnowing;

    /// <summary>A key that changes when the rows shown change (the 40 ms fill plays only then).</summary>
    public string RowsDigest => string.Join('|', Tasks.Select(t => t.TaskId + ":" + t.Title + ":" + t.After));
}

/// <summary>
/// M3-14: the plan on disk as display records. Pure, like <see cref="BoardDisplay"/>: the same snapshot gives the same
/// words, so every rule is tested on Linux and the view only draws.
/// </summary>
public static class ConversationDisplay
{
    public static PlanPane? Pane(PlanSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Plan is not { } plan)
            return null;
        var numbers = plan.Tasks.Select((t, i) => (t.Id, i + 1)).ToDictionary(p => p.Id, p => p.Item2, StringComparer.Ordinal);
        var tasks = plan.Tasks.Select((t, i) => Row(t, i + 1, numbers, plan.Skills)).ToList();
        var goals = plan.Spec.GlobalCriteria.Select((g, i) => new GoalRow((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), g.Text)).ToList();
        // M3-22k: each piece of know-how with its role and whether the plan adds, improves or reuses it.
        var skills = plan.Skills.Count > 0
            ? plan.Skills.Select(s => ConversationText.Skill(s.Name, s.Role, s.Change, s.EditedOutsidePlan)).ToList()
            : plan.Tasks.SelectMany(t => t.Skills).Distinct(StringComparer.Ordinal).ToList();
        var errors = plan.Report.Errors.Select(e => Issue(e, plan, numbers, isError: true)).ToList();
        var warnings = Warnings(plan, numbers);
        var eyebrow = snapshot.Approved ? ConversationText.ApprovedPaneEyebrow
            : errors.Count > 0 ? ConversationText.ProblemsEyebrow : ConversationText.ProposedEyebrow;
        // M3-15 review F-01: the limit the run will use (Settings' feature limit and the covering consent's, the smaller).
        var limit = AutonomyConsents.EffectiveCap(snapshot.SettingsCapUsd, snapshot.Consent) is { } usd ? ShellText.Usd(usd) : ConversationText.NoLimit;
        return new PlanPane(eyebrow, plan.Spec.Title, goals, tasks, limit,
            skills.Count == 0 ? ConversationText.NoneNeeded : string.Join(", ", skills), errors, warnings)
        {
            Setup = string.Join(", ", plan.Tasks.SelectMany(t => t.Setup).Distinct(StringComparer.Ordinal)),
            WarningsTitle = snapshot.Approved ? ConversationText.WorthKnowingApproved : ConversationText.WorthKnowing,
            TryIt = PlanTryIt.Of(plan.Spec.TryIt),
        };
    }

    private static PlanTaskRow Row(TaskDocument task, int number, Dictionary<string, int> numbers, IReadOnlyList<PlannedSkill> skills)
    {
        string KnowHow(string name) => skills.FirstOrDefault(s => s.Name == name) is { } s ? ConversationText.Skill(name, s.Role, s.Change, s.EditedOutsidePlan) : name;
        var after = task.DependsOn.Select(d => numbers.TryGetValue(d, out var n) ? n : 0).Where(n => n > 0).Order().ToList();
        return new PlanTaskRow(task.Id, number.ToString(System.Globalization.CultureInfo.InvariantCulture), task.Title,
            after.Count == 0 ? ConversationText.StartsFirst : ConversationText.After(after),
            ConversationText.Difficulty(task.Tier), string.Join("\n", task.Proof), string.Join("\n", task.Scope), string.Join(", ", task.Skills.Select(KnowHow)))
        {
            Proof = BoardText.Proof(task.ProofName, task.Proof.Count > 0 ? task.Proof[0] : null), // M3-22d: the setup has its own row
        };
    }

    /// <summary>
    /// The advisory lines; M3-22c: scope findings name their path and merge, one line per path listing every task that
    /// mentions it ("Tasks 1 and 6 mention README.md, …"), at the place of its first finding.
    /// </summary>
    private static List<IssueRow> Warnings(WrittenPlan plan, Dictionary<string, int> numbers)
    {
        var rows = new List<IssueRow>();
        var merged = new HashSet<string>(StringComparer.Ordinal);
        var warnings = plan.Report.Warnings;
        foreach (var w in warnings)
        {
            if (w.Code != PlanCodes.ScopeCite || w.Path is not { } path)
            {
                rows.Add(Issue(w, plan, numbers, isError: false));
                continue;
            }
            if (!merged.Add(path))
                continue;
            var same = warnings.Where(o => o.Code == PlanCodes.ScopeCite && string.Equals(o.Path, path, StringComparison.Ordinal)).ToList();
            var tasks = same.Select(o => o.TaskId is { } id && numbers.TryGetValue(id, out var n) ? n : 0).Where(n => n > 0).Distinct().Order().ToList();
            rows.Add(new IssueRow(ConversationText.ScopeCite(tasks, path), false, w.Code, string.Join("\n", same.Select(o => o.Detail))));
        }
        return rows;
    }

    private static IssueRow Issue(PlanIssue issue, WrittenPlan plan, Dictionary<string, int> numbers, bool isError)
    {
        int? task = issue.TaskId is { } id && numbers.TryGetValue(id, out var n) ? n : null;
        var text = ConversationText.Issue(issue.Code, task);
        if (issue.Code == PlanCodes.Uncovered)
        {
            var goals = plan.Spec.GlobalCriteria;
            var index = goals.ToList().FindIndex(g => issue.Detail.Contains("criterion " + g.Ref + " ", StringComparison.Ordinal));
            if (index >= 0)
                text = ConversationText.GoalUnchecked(index + 1, goals[index].Text);
        }
        return new IssueRow(text, isError, issue.Code, issue.Detail);
    }

    /// <summary>The plan's problem panel: "The plan came back incomplete" when the plan or a task file cannot be read (C).</summary>
    public static bool IsIncomplete(PlanPane pane)
    {
        ArgumentNullException.ThrowIfNull(pane);
        return pane.Tasks.Count == 0 && pane.HasErrors;
    }
}

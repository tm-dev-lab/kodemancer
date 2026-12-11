using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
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

    /// <summary>What Narrator reads for the row: "Task 2, Let the server send the export, After task 1".</summary>
    public string Name => ConversationText.TaskRowName(Number, Title, After);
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
        var tasks = plan.Tasks.Select((t, i) => Row(t, i + 1, numbers)).ToList();
        var goals = plan.Spec.GlobalCriteria.Select((g, i) => new GoalRow((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), g.Text)).ToList();
        var skills = plan.Tasks.SelectMany(t => t.Skills).Distinct(StringComparer.Ordinal).ToList();
        var errors = plan.Report.Errors.Select(e => Issue(e, plan, numbers, isError: true)).ToList();
        var warnings = plan.Report.Warnings.Select(w => Issue(w, plan, numbers, isError: false)).ToList();
        var eyebrow = snapshot.Approved ? ConversationText.ApprovedPaneEyebrow
            : errors.Count > 0 ? ConversationText.ProblemsEyebrow : ConversationText.ProposedEyebrow;
        // M3-15 review F-01: the limit the run will use (Settings' feature limit and the covering consent's, the smaller).
        var limit = AutonomyConsents.EffectiveCap(snapshot.SettingsCapUsd, snapshot.Consent) is { } usd ? ShellText.Usd(usd) : ConversationText.NoLimit;
        return new PlanPane(eyebrow, plan.Spec.Title, goals, tasks, limit,
            skills.Count == 0 ? ConversationText.NoneNeeded : string.Join(", ", skills), errors, warnings);
    }

    private static PlanTaskRow Row(TaskDocument task, int number, Dictionary<string, int> numbers)
    {
        var after = task.DependsOn.Select(d => numbers.TryGetValue(d, out var n) ? n : 0).Where(n => n > 0).Order().ToList();
        return new PlanTaskRow(task.Id, number.ToString(System.Globalization.CultureInfo.InvariantCulture), task.Title,
            after.Count == 0 ? ConversationText.StartsFirst : ConversationText.After(after),
            ConversationText.Difficulty(task.Tier), string.Join("\n", [.. task.Setup.Select(ConversationText.PreparesFirst), .. task.Proof]), string.Join("\n", task.Scope), string.Join(", ", task.Skills));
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

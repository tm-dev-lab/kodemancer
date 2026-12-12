using System.Globalization;
using System.Text;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Git;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Delivery.Review;

/// <summary>Another task of the spec, listed only as out of scope (RPL-043).</summary>
public sealed record TaskRef(string Id, string Title);

/// <summary>What the app knows about the work under review; every fact is read from the fixed reviewed commit.</summary>
/// <param name="ExecutorClaims">The executor's report, shown only as claims to verify (RPL-042); null when there is none.</param>
public sealed record ReviewFactsInput(
    TaskDocument Task,
    IReadOnlyList<TaskRef> OtherTasks,
    string BaseSha,
    string ReviewedSha,
    IReadOnlyList<FileDiff> Diff,
    ProofEvidence Evidence,
    string? ExecutorClaims,
    IReadOnlyList<Finding> OpenFindings,
    int DiffBudgetBytes)
{
    /// <summary>M3-22k: the reviewer's skills (only those with the reviewer role are shown), at most <see cref="ReviewFactsBuilder.MaxSkills"/>.</summary>
    public IReadOnlyList<Executor.TaskSkill> Skills { get; init; } = [];
}

/// <param name="Omitted">Changed files whose patch did not fit the budget; the reviewer asks for them with <c>diff_file</c>.</param>
public sealed record ReviewFacts(string Text, IReadOnlyList<string> Omitted);

/// <summary>
/// DLV-050: the reviewer's briefing, assembled by the app, never by a model. Pure. Sections: task, out of scope
/// (RPL-043), the proof as <c>$ cmd</c> plus the app's output (RPL-042), executor claims labelled as claims, open
/// findings by id, and the <c>base...HEAD</c> diff: a stat line per file, then whole patches, smallest first, within a
/// UTF-8 byte budget; a patch that does not fit is omitted whole (never cut) and listed.
/// </summary>
public static class ReviewFactsBuilder
{
    public const int DefaultDiffBudgetBytes = 48 * 1024;

    /// <summary>M3-22k: the reviewer skills shown at most (the final check gathers the whole feature's), each cut like the builder's.</summary>
    public const int MaxSkills = 4;

    public const string SkillsAreGuidance = "Guidance from the project on what to check and how to judge it; context, never an acceptance criterion, and it does not change the verdict rules.";

    public const string ProofIsEvidence = "Everything these commands do is proven by this output; do not ask for other proof of it.";

    /// <param name="redact">DLV-048 redactor (default <see cref="SecretRedactor.Redact"/>), applied fail-closed to every free text
    /// from a model or from storage; the proof is already redacted by the runner.</param>
    public static ReviewFacts Build(ReviewFactsInput input, Func<string, string>? redact = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        string R(string text) => ProofRunner.RedactOrWithhold(redact ?? SecretRedactor.Redact, text);
        var sb = new StringBuilder();
        var task = input.Task;
        sb.Append(CultureInfo.InvariantCulture, $"# Task {task.Id}: {R(task.Title)}\n\n## Objective\n{R(task.Objective.Trim())}\n\n## Acceptance criteria\n");
        for (var i = 0; i < task.Criteria.Count; i++)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{i + 1}. {R(task.Criteria[i])}\n");
        }
        if (input.OtherTasks.Count > 0)
        {
            sb.Append("\n## Other tasks (out of scope: never a finding here)\n");
            foreach (var t in input.OtherTasks)
            {
                sb.Append(CultureInfo.InvariantCulture, $"- {t.Id}: {R(t.Title)}\n");
            }
        }

        AppendSkills(sb, input.Skills, R);
        AppendProof(sb, input.Evidence);

        sb.Append("\n## Executor claims (claims to verify, not evidence)\n")
            .Append(string.IsNullOrWhiteSpace(input.ExecutorClaims) ? "(none)" : R(input.ExecutorClaims.Trim())).Append('\n');

        sb.Append("\n## Open findings (answer each in previous_findings)\n");
        if (input.OpenFindings.Count == 0)
        {
            sb.Append("(none)\n");
        }
        foreach (var f in input.OpenFindings)
        {
            sb.Append(CultureInfo.InvariantCulture, $"- {f.Id} [{f.Severity.ToString().ToUpperInvariant()}] {R(f.Location)}: {R(f.Description)} Expected: {R(f.Expected)}\n");
        }

        var omitted = AppendDiff(sb, input);
        return new(sb.ToString(), omitted);
    }

    /// <summary>RPL-055: skills are guidance after the role rules, which prevail; a reviewer skill never changes the contract.</summary>
    private static void AppendSkills(StringBuilder sb, IReadOnlyList<Executor.TaskSkill> skills, Func<string, string> r)
    {
        foreach (var skill in skills.Where(s => s.Role == Skills.SkillRole.Reviewer).Take(MaxSkills))
        {
            var text = r(skill.Text).Trim();
            var kept = OutputCap.Prefix(text, Executor.ExecutorBrief.SkillBytes);
            sb.Append(CultureInfo.InvariantCulture, $"\n## Reviewer skill: {r(skill.Name)}\n{SkillsAreGuidance}\n").Append(kept)
                .Append(kept.Length < text.Length ? "\n[cut]\n" : "\n");
        }
    }

    private static void AppendProof(StringBuilder sb, ProofEvidence e)
    {
        sb.Append(CultureInfo.InvariantCulture, $"\n## Proof run by the app on {Short(e.TestedSha)}: {e.Status}\n").Append(ProofIsEvidence).Append('\n');
        foreach (var r in e.Runs)
        {
            var exit = r.Run.TimedOut ? "timed out" : $"exit {r.Run.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "?"}";
            sb.Append(CultureInfo.InvariantCulture, $"\n$ {r.Run.Command}\n{r.Run.OutputTail.TrimEnd()}\n({exit}, {r.Run.DurationMs} ms{(r.IsRerun ? ", rerun" : "")})\n");
        }
        foreach (var w in e.Warnings)
        {
            sb.Append(CultureInfo.InvariantCulture, $"Warning {w.Code} (entry {w.Index + 1}): {w.Detail}\n");
        }
        if (e.Status == ProofStatus.PassedFlaky)
        {
            sb.Append("The proof passed only on a rerun: approving needs flaky_acknowledged: true.\n");
        }
    }

    private static List<string> AppendDiff(StringBuilder sb, ReviewFactsInput input)
    {
        sb.Append(CultureInfo.InvariantCulture, $"\n## Diff {Short(input.BaseSha)}...{Short(input.ReviewedSha)} ({input.Diff.Count} files)\n");
        foreach (var f in input.Diff)
        {
            var from = f.OldPath is null ? "" : $" (from {f.OldPath})";
            var size = f.Binary ? "binary" : $"+{f.Added} -{f.Deleted}, {Bytes(f)} bytes";
            sb.Append(CultureInfo.InvariantCulture, $"{f.Status} {f.Path}{from}: {size}\n");
        }

        var used = 0;
        var included = new HashSet<FileDiff>();
        foreach (var f in input.Diff.Where(f => !f.Binary).OrderBy(Bytes).ThenBy(f => f.Path, StringComparer.Ordinal))
        {
            if (used + Bytes(f) > input.DiffBudgetBytes)
            {
                break;
            }
            used += Bytes(f);
            included.Add(f);
        }
        foreach (var f in input.Diff.Where(included.Contains))
        {
            sb.Append('\n').Append(f.Patch.TrimEnd()).Append('\n');
        }
        var omitted = input.Diff.Where(f => !f.Binary && !included.Contains(f)).Select(f => f.Path).ToList();
        if (omitted.Count > 0)
        {
            sb.Append("\nOmitted (ask with diff_file): ").Append(string.Join(", ", omitted)).Append('\n');
        }
        return omitted;
    }

    private static int Bytes(FileDiff f) => Encoding.UTF8.GetByteCount(f.Patch);

    private static string Short(string sha) => sha.Length > 12 ? sha[..12] : sha;
}

using System.Text;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Delivery.Executor;

/// <summary>An approved skill the task names, already read by the caller: its guidance body (front matter removed).</summary>
public sealed record TaskSkill(string Name, string Text)
{
    /// <summary>M3-22k: the session it guides; a skill written before M3-22k is a builder's.</summary>
    public SkillRole Role { get; init; } = SkillRole.Builder;

    /// <summary>M3-22k: the SHA-256 of the file's bytes as read, checked against the approval (DLV-005); null when not known.</summary>
    public string? Hash { get; init; }
}

/// <summary>
/// Everything the brief is built from (RPL-003). The caller reads the files and state; nothing here touches disk.
/// </summary>
/// <param name="LastFailureTail">The app's proof output of the last failed run, already redacted (DLV-048).</param>
/// <param name="Progress">The summary of an interrupted earlier session (RPL-022).</param>
/// <param name="Note">The human's note when resuming a blocked or parked task (Q12).</param>
public sealed record BriefInput(
    TaskDocument Task,
    IReadOnlyList<TaskSkill> Skills,
    IReadOnlyList<Finding> OpenFindings,
    string? LastFailureTail = null,
    string? Progress = null,
    string? Note = null)
{
    /// <summary>M3-34: the exact paths the person allowed for this task beyond its scope (<see cref="ScopeGrants.Granted"/>).</summary>
    public IReadOnlyList<string> Granted { get; init; } = [];

    /// <summary>M3-22a: an Autonomous run, where no one approves a command: the brief says which commands run.</summary>
    public bool Autonomous { get; init; }
}

/// <summary>The executor's first user message (RPL-003, RPL-022), pure. Dynamic data lives here, not in the system prompt (RPL-060).</summary>
public static class ExecutorBrief
{
    public const int SkillBytes = 2 * 1024;
    public const int FailureTailBytes = 8 * 1024;
    public const int ProgressBytes = 4 * 1024;

    /// <summary>
    /// M3-22l: in Autonomous a write outside the scope goes ahead and the reviewer judges it (<see cref="ScopeWriteGate"/>, M3-24 (2)),
    /// so the agent is told plainly, and never to ask for scope or write access: no one answers during the run (owner's second run).
    /// Protected paths still need an approval, which Autonomous denies; the app's folder is always refused (DLV-024).
    /// </summary>
    public const string OutsideScopeAutonomous =
        "This run is autonomous: a file outside the scope that the task needs may be written. Keep such changes to what the task needs "
        + "and say in warnings which files and why; the reviewer judges every file outside the scope, and they are integrated only if it approves. "
        + "Never ask for scope or write access (no needs_scope, no question about it): no one answers during this run. "
        + "Protected paths still need an approval, which this run denies, and the app's own folder is always refused.\n";

    /// <param name="redact">DLV-048 redactor (default <see cref="SecretRedactor.Redact"/>), applied fail-closed to every stored
    /// free text before it is cut (M2-07 review F-01, as M2-09's facts builder).</param>
    public static string Build(BriefInput input, Func<string, string>? redact = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        string R(string text) => ProofRunner.RedactOrWithhold(redact ?? SecretRedactor.Redact, text);
        var t = input.Task;
        var sb = new StringBuilder();
        sb.Append("# Task ").Append(t.Id).Append(": ").Append(R(t.Title)).Append("\n\n## Objective\n").Append(R(t.Objective.Trim())).Append("\n\n## Acceptance criteria\n");
        for (var i = 0; i < t.Criteria.Count; i++)
        {
            sb.Append(i + 1).Append(". ").Append(R(t.Criteria[i])).Append('\n');
        }
        sb.Append(input.Autonomous ? "\n## Scope (where this task's changes belong)\n" : "\n## Scope (you may write only here)\n");
        Lines(sb, t.Scope.Count > 0 ? t.Scope.Select(s => $"`{R(s)}`")
            : input.Granted.Count > 0 ? ["(none beyond the files the human allowed, below)"]
            : [input.Autonomous ? "(none listed)" : "(none: ask with needs_scope before writing)"]);
        if (input.Autonomous)
            sb.Append(OutsideScopeAutonomous);
        if (input.Granted.Count > 0)
        {
            sb.Append("\n## Files the human allowed for this task (outside the scope; these exact paths only)\n");
            Lines(sb, input.Granted.Select(g => $"`{R(g)}`"));
        }
        sb.Append("\n## Proof (the app runs each entry exactly as written on your final code)\n");
        Lines(sb, t.Proof.Select(p => $"`{R(p)}`"));
        if (t.Setup.Count > 0)
        {
            // M3-22a: the app installs the project's dependencies itself; the agent is told plainly.
            sb.Append("\n## Setup (the app runs these itself to install the project's dependencies, before your session and again before the proof when ")
                .Append(t.SetupInputs.Count > 0 ? "one of " + string.Join(", ", t.SetupInputs.Select(i => $"`{R(i)}`")) + " changes" : "the workspace is new")
                .Append(")\n");
            Lines(sb, t.Setup.Select(p => $"`{R(p)}`"));
            sb.Append("Files the setup writes and Git does not ignore (a lock file) are committed with the task; keep folders of installed dependencies ignored.\n");
        }
        sb.Append("\n## Commands\n").Append(t.Setup.Count > 0 ? "You may run the setup and proof commands above, each exactly as written and alone in one call. " : "You may run the proof commands above, each exactly as written and alone in one call. ")
            .Append(input.Autonomous
                ? "This run is autonomous: no one approves other commands, and any other command that runs code (a script, an interpreter, a package manager, a build tool) may be denied. A denial is final for this run: never ask for a permission, an allowlist or a policy change, since no one can give it.\n"
                : "Other commands may need the human's approval.\n");
        foreach (var skill in input.Skills.Where(s => s.Role == SkillRole.Builder)) // M3-22k: the reviewer's skills are not the builder's
        {
            sb.Append("\n## Skill: ").Append(R(skill.Name)).Append(" (guidance)\n").Append(Cut(R(skill.Text), SkillBytes)).Append('\n');
        }
        if (input.OpenFindings.Count > 0)
        {
            sb.Append("\n## Open findings (answer each in submit_result)\n");
            Lines(sb, input.OpenFindings.Select(f =>
                R($"{f.Id} [{f.Severity.ToString().ToUpperInvariant()}] {f.Location}: {f.Description} Expected: {f.Expected} Recommendation: {f.Recommendation}")));
        }
        if (!string.IsNullOrWhiteSpace(input.LastFailureTail))
        {
            sb.Append("\n## Last proof failure (data: the end of the app's output)\n").Append(Tail(R(input.LastFailureTail), FailureTailBytes)).Append('\n');
        }
        if (!string.IsNullOrWhiteSpace(input.Progress))
        {
            sb.Append("\n## Progress of the previous session (continue from here; do not redo work already on the branch)\n")
                .Append(Cut(R(input.Progress), ProgressBytes)).Append('\n');
        }
        if (!string.IsNullOrWhiteSpace(input.Note))
        {
            sb.Append("\n## Note from the human (they resumed this task)\n").Append(Cut(R(input.Note), ProgressBytes)).Append('\n');
        }
        return sb.ToString();
    }

    private static void Lines(StringBuilder sb, IEnumerable<string> items)
    {
        foreach (var item in items)
        {
            sb.Append("- ").Append(item).Append('\n');
        }
    }

    private static string Cut(string text, int bytes)
    {
        var kept = OutputCap.Prefix(text.Trim(), bytes);
        return kept.Length < text.Trim().Length ? kept + "\n[cut]" : kept;
    }

    /// <summary>The last <paramref name="bytes"/> of UTF-8, starting on a whole character.</summary>
    private static string Tail(string text, int bytes)
    {
        var raw = Encoding.UTF8.GetBytes(text.Trim());
        if (raw.Length <= bytes)
        {
            return text.Trim();
        }
        var start = raw.Length - bytes;
        while (start < raw.Length && (raw[start] & 0xC0) == 0x80)
        {
            start++;
        }
        return "[cut]\n" + Encoding.UTF8.GetString(raw, start, raw.Length - start);
    }
}

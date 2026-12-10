namespace Kodemancer.Core.Permissions;

/// <summary>Command-permission mode per project (BLUEPRINT 4.1).</summary>
public enum PermissionMode
{
    /// <summary>Everything that is not denied asks the human.</summary>
    Ask,

    /// <summary>The default: allowlisted commands run, the rest asks, denied commands are refused.</summary>
    Allowlist,

    /// <summary>
    /// Anything not denied runs inside the Job Object limits (processes, memory, time; not where files are written);
    /// dangerous commands still go to the human (LTP-080..LTP-085).
    /// </summary>
    FullAuto,
}

/// <summary>Agent roles of the permission matrix (LTP-039).</summary>
public enum AgentRole
{
    Architect,
    Developer,
    Reviewer,
}

/// <summary>Outcome of the pure evaluator (LTP-067).</summary>
public enum Verdict
{
    Allow,
    NeedsApproval,
    Deny,
}

/// <summary>An evaluator outcome with a model-facing reason for denials.</summary>
public sealed record Evaluation(Verdict Verdict, string? Reason = null)
{
    public static Evaluation Allowed { get; } = new(Verdict.Allow);

    public static Evaluation Approval { get; } = new(Verdict.NeedsApproval);

    public static Evaluation Denied(string reason) => new(Verdict.Deny, reason);

    /// <summary>
    /// Market audit Q7: NeedsApproval that only the human (or the LTP-084 judge seam) may grant, once,
    /// with <paramref name="reason"/> shown in the prompt. Never Allow by allowlist, "run", "always" or Full auto.
    /// </summary>
    public static Evaluation HumanOnly(string reason) => new(Verdict.NeedsApproval, reason) { OnceOnly = true };

    /// <summary>LTP-058 (Kodemancer override): refused with guidance, but not a denial under LTP-018.</summary>
    public static Evaluation Guidance(string reason) => new(Verdict.Deny, reason) { IsDenial = false };

    /// <summary>See <see cref="HumanOnly"/>.</summary>
    public bool OnceOnly { get; init; }

    /// <summary>A stable code for callers that report one (<see cref="CommandShape.TooComplexCode"/>); null otherwise.</summary>
    public string? Code { get; init; }

    /// <summary>A Deny that counts for LTP-018; false for the elevation guidance.</summary>
    public bool IsDenial { get; init; } = true;
}

/// <summary>Why a command needs a human even in Full auto.</summary>
public enum DangerKind
{
    None,

    /// <summary>LTP-080/LTP-081: hard exclusions; never auto-approved, never sent to a judge.</summary>
    Excluded,

    /// <summary>LTP-083: constructs that cannot be decided from text; the judge seam, else the human.</summary>
    Doubt,
}

/// <summary>Result of the dangerous-command classifier.</summary>
public sealed record DangerAssessment(DangerKind Kind, string? Reason = null)
{
    public static DangerAssessment Safe { get; } = new(DangerKind.None);

    /// <summary>
    /// M3-24 (F-04): a <see cref="DangerKind.Doubt"/> whose only doubt is that the text cannot be judged (a shell, wrapper or
    /// interpreter, a variable or substitution, LTP-083). No fact places it on the workspace root or outside it (LTP-082 doubts
    /// are false here), and (F-07) no target of wrapped code is computed at run time (<c>$HOME</c>, <c>~</c>, a bare <c>cd</c>).
    /// Autonomous mode runs these unattended instead of denying them. Nothing confines them at run time: the Job Object limits
    /// processes, memory and time, not where files are written, and the folder boundary is a static check of the command
    /// text; interpreter code the gate cannot read is the accepted residual risk of Full auto.
    /// </summary>
    public bool OpaqueOnly { get; init; }
}

/// <summary>
/// A project's command policy: <c>allowed_commands</c> and <c>denied_commands</c> globs (LTP-071),
/// and the mode. There is no project test command (BLUEPRINT principle 9): proof commands belong to the run
/// (<see cref="ApprovalContext.ProofCommands"/>, LTP-074 a). Built-in denies are always added by the evaluator.
/// </summary>
public sealed record CommandPolicy
{
    public CommandPolicy(IEnumerable<string>? allowed = null, IEnumerable<string>? denied = null)
    {
        Allowed = Normalize(allowed);
        Denied = Normalize(denied);
    }

    public IReadOnlyList<string> Allowed { get; }

    public IReadOnlyList<string> Denied { get; }

    public PermissionMode Mode { get; init; } = PermissionMode.Allowlist;

    public static CommandPolicy Empty { get; } = new();

    public CommandPolicy WithAllowed(string pattern) =>
        new(Allowed.Append(pattern), Denied) { Mode = Mode };

    // LTP-071: patterns are whitespace-normalized when loaded; empty ones are dropped.
    private static List<string> Normalize(IEnumerable<string>? patterns) =>
        (patterns ?? []).Select(GlobPattern.NormalizeWhitespace).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToList();
}

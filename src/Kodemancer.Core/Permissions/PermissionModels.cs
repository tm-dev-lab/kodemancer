namespace Kodemancer.Core.Permissions;

/// <summary>Command-permission mode per project (BLUEPRINT 4.1).</summary>
public enum PermissionMode
{
    /// <summary>Everything that is not denied asks the human.</summary>
    Ask,

    /// <summary>The default: allowlisted commands run, the rest asks, denied commands are refused.</summary>
    Allowlist,

    /// <summary>Anything not denied runs inside the Job Object limits; dangerous commands still go to the human (LTP-080..LTP-085).</summary>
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
}

/// <summary>
/// A project's command policy: <c>allowed_commands</c> and <c>denied_commands</c> globs (LTP-071),
/// the mode, and the project test command that never prompts (LTP-074 a). Built-in denies are
/// always added by the evaluator and cannot be removed here.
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

    /// <summary>Exact test command (compared by grant key, LTP-073); runs without a prompt for Developer and Reviewer.</summary>
    public string? TestCommand { get; init; }

    public static CommandPolicy Empty { get; } = new();

    public CommandPolicy WithAllowed(string pattern) =>
        new(Allowed.Append(pattern), Denied) { Mode = Mode, TestCommand = TestCommand };

    // LTP-071: patterns are whitespace-normalized when loaded; empty ones are dropped.
    private static List<string> Normalize(IEnumerable<string>? patterns) =>
        (patterns ?? []).Select(GlobPattern.NormalizeWhitespace).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToList();
}

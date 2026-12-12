namespace Kodemancer.Core.Permissions;

/// <summary>A human decision, and the scope actually applied (LTP-078).</summary>
public enum ApprovalDecision
{
    Once,
    Run,
    Always,
    Deny,
}

/// <summary>Who asks: project, run, role, task and the execution a Stop applies to (LTP-076, LTP-078).</summary>
public sealed record ApprovalContext(string ProjectId, string RunId, AgentRole Role, string? TaskId = null, string? ExecutionId = null)
{
    /// <summary>
    /// The proof commands of the task being run (BLUEPRINT principle 9, LTP-074 a), set once per run by the caller.
    /// Each runs without a prompt for the Developer and Reviewer roles, matched by exact grant key (LTP-073).
    /// </summary>
    public IReadOnlyList<string> ProofCommands { get; init; } = [];
}

/// <summary>A command waiting for the human. <see cref="CommandText"/> is the text the model wrote.</summary>
public sealed record ApprovalRequest(ApprovalContext Context, string CommandText, bool Windows)
{
    /// <summary>Why the human is asked, shown in the prompt (practice Q7: out-of-root paths, whitelist misses).</summary>
    public string? Reason { get; init; }

    /// <summary>practice Q7: only "once" or "deny" apply; no run grant, no "always", never auto-run.</summary>
    public bool OnceOnly { get; init; }

    /// <summary>M1-20: a file change under a protected path; <see cref="CommandText"/> is the tool and the relative path.</summary>
    public bool IsFileWrite { get; init; }

    /// <summary>
    /// M1-18b: a shell line asks once for every part that needs the human. Empty for a plain command. "Always" is saved
    /// per part (its canonical command), never for the whole line; a once-only part blocks the line's run grant.
    /// </summary>
    public IReadOnlyList<ApprovalPart> Parts { get; init; } = [];
}

/// <summary>One part of a shell line that needs the human, with why (M1-18b).</summary>
/// <param name="Command">The part's canonical command (cmdlet aliases resolved), or the unknown fragment.</param>
/// <param name="Reason">Why it asks.</param>
public sealed record ApprovalPart(string Command, string Reason)
{
    /// <summary>Only the human, this time: no "always" for this part and no run grant for the line (practice Q7).</summary>
    public bool OnceOnly { get; init; }

    /// <summary>The gate offers "always" for this part; the broker still re-checks LTP-072 on <see cref="Command"/>.</summary>
    public bool AlwaysCandidate { get; init; }

    /// <summary>Why "always" is not offered when <see cref="AlwaysCandidate"/> is false.</summary>
    public AlwaysDeniedReason NotAlways { get; init; } = AlwaysDeniedReason.Generic;

    /// <summary>An unknown fragment: the prompt highlights it.</summary>
    public bool IsFragment { get; init; }
}

/// <summary>What the requester gets back. Once, Run and Always all execute (LTP-074).</summary>
public sealed record ApprovalOutcome(bool Approved, ApprovalDecision Applied, bool Persisted = false, string? Reason = null)
{
    /// <summary>LTP-074: the denial text the model sees.</summary>
    public const string DeniedMessage = "Command execution denied by user policy. Proceed without this command or use an alternative.";

    /// <summary>M1-20: the denial text for a file change under a protected path (LTP-074 wording).</summary>
    public const string WriteDeniedMessage = "File change denied by user policy. Proceed without this change or use an alternative.";

    public static ApprovalOutcome Denied(string reason) => new(false, ApprovalDecision.Deny, false, reason);

    /// <summary>M3-22b: the approver's stable code for a denial (Autonomous mode's own); null means a plain approval denial.</summary>
    public string? Code { get; init; }
}

public enum ResolveStatus
{
    Resolved,

    /// <summary>LTP-075: malformed, unknown, another project's, already resolved or abandoned; all alike.</summary>
    NotPending,
}

public sealed record ResolveResult(ResolveStatus Status, ApprovalDecision? Applied = null, bool Persisted = false);

/// <summary>A pending request as shown to the UI; the command is redacted and truncated (LTP-077).</summary>
public sealed record PendingApproval(string RequestId, string ProjectId, AgentRole Role, string? TaskId, string Command, bool AlwaysAllowed, string? AlwaysDeniedReason)
{
    /// <summary>Why the human is asked (redacted), when the gate gave one (practice Q7).</summary>
    public string? Reason { get; init; }

    /// <summary>Only "once" and "deny" are offered (practice Q7).</summary>
    public bool OnceOnly { get; init; }

    /// <summary>M1-20: a file change, not a command.</summary>
    public bool IsFileWrite { get; init; }

    /// <summary>M1-18b: the parts of a shell line that need the human (redacted), each with its reason.</summary>
    public IReadOnlyList<PendingPart> Parts { get; init; } = [];
}

/// <summary>A part of a pending shell line as shown to the UI (M1-18b). Text is redacted.</summary>
public sealed record PendingPart(string Command, string Reason, bool OnceOnly, bool AlwaysAllowed, string? AlwaysDeniedReason, bool IsFragment);

/// <summary>Permission events for the UI and the session log. Command text is always redacted (LTP-077, LTP-085).</summary>
public abstract record PermissionEvent(string ProjectId);

/// <summary>LTP-077 <c>permission_requested</c>.</summary>
public sealed record PermissionRequested(PendingApproval Request) : PermissionEvent(Request.ProjectId);

/// <summary>LTP-075/LTP-076 <c>permission_resolved</c> with the scope applied.</summary>
public sealed record PermissionResolved(string ProjectId, string RequestId, ApprovalDecision Applied, bool Persisted, string? Reason) : PermissionEvent(ProjectId);

/// <summary>LTP-085: every Full auto approval is announced with the stable code.</summary>
public sealed record CommandAutoApproved(string ProjectId, AgentRole Role, string? TaskId, string Command, string? JudgeReason) : PermissionEvent(ProjectId)
{
    public const string StableCode = "run.auto_approved";

    public string Code { get; } = StableCode;
}

/// <summary>LTP-084 judge refusals are announced too.</summary>
public sealed record CommandJudgeRefused(string ProjectId, AgentRole Role, string? TaskId, string Command, string Reason) : PermissionEvent(ProjectId);

/// <summary>LTP-080: settings could not be read; emitted once per run.</summary>
public sealed record PermissionSettingsWarning(string ProjectId, string RunId, string Message) : PermissionEvent(ProjectId);

public interface IPermissionEventSink
{
    /// <summary>Must not throw.</summary>
    void Publish(PermissionEvent permissionEvent);
}

/// <summary>Collects events in memory (tests, CLI log).</summary>
public sealed class RecordingEventSink : IPermissionEventSink
{
    private readonly Lock _gate = new();
    private readonly List<PermissionEvent> _events = [];

    public IReadOnlyList<PermissionEvent> Events
    {
        get
        {
            lock (_gate)
            {
                return _events.ToList();
            }
        }
    }

    public void Publish(PermissionEvent permissionEvent)
    {
        lock (_gate)
        {
            _events.Add(permissionEvent);
        }
    }
}

/// <summary>Verdict of the LTP-084 judge.</summary>
public sealed record JudgeVerdict(bool Safe, string Reason);

/// <summary>
/// LTP-084 seam: the LLM judge for LTP-083 doubts. Not implemented in M1; without a judge every
/// doubt goes to the human. A null verdict (error, timeout, invalid reply) also means the human.
/// </summary>
public interface ICommandJudge
{
    Task<JudgeVerdict?> JudgeAsync(string redactedCommand, string doubt, CancellationToken ct);
}

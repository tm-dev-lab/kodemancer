using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Permissions;

/// <summary>
/// The real <see cref="ICommandGate"/>: the LTP-074 pipeline over the pure evaluator, the three
/// modes of BLUEPRINT 4.1 and the approval broker. Structural checks (LTP-053, LTP-054) already
/// ran in <see cref="CommandPreparer"/>; approval wait time is outside the command time limit (LTP-059).
/// </summary>
public sealed partial class PolicyCommandGate : ICommandGate, IWriteGate
{
    private readonly IPolicyStore _store;
    private readonly IApprovalBroker _broker;
    private readonly IPermissionEventSink _events;
    private readonly Func<ApprovalContext> _context;
    private readonly ICommandJudge? _judge;
    // LTP-080: the invalid-settings warning and the legacy-field notice each have their own once-per-run
    // slot, so an earlier notice never suppresses a later fallback-to-Ask warning in the same run.
    private readonly HashSet<string> _warnedRuns = new(StringComparer.Ordinal);
    private readonly HashSet<string> _noticedRuns = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    /// <param name="store">Project settings, re-read on every command (LTP-074 c).</param>
    /// <param name="broker">Human approvals.</param>
    /// <param name="events">Auto-approval announcements (LTP-085) and settings warnings (LTP-080).</param>
    /// <param name="context">The current project, run, role, task and execution.</param>
    /// <param name="judge">LTP-084 seam; null sends every doubt to the human.</param>
    public PolicyCommandGate(
        IPolicyStore store, IApprovalBroker broker, IPermissionEventSink events, Func<ApprovalContext> context, ICommandJudge? judge = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(broker);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(context);
        _store = store;
        _broker = broker;
        _events = events;
        _context = context;
        _judge = judge;
    }

    /// <summary>Apply Windows program-name rules; defaults to the current OS.</summary>
    public bool Windows { get; init; } = OperatingSystem.IsWindows();

    /// <summary>
    /// M3-24 (F-04, owner: "everything runs within the app's limits"): Autonomous mode. In Full auto an LTP-083 doubt that is
    /// only opaque (<see cref="DangerAssessment.OpaqueOnly"/>: a shell, interpreter or build tool, dynamic text in a plain
    /// program's arguments) runs, announced (LTP-085), instead of going to the judge or the human. Exclusions (LTP-080/081),
    /// protected paths and LTP-082 doubts (the root, a path not placeable inside it), targets computed at run time in wrapped
    /// code (F-07), out-of-root arguments and whitelist misses still go to the broker, which denies them in Autonomous mode.
    /// What runs is not confined at run time: the Job Object limits processes, memory and time, not where files are written,
    /// and the folder boundary is a static check of the command text; interpreter code the gate cannot read is the accepted
    /// residual risk of Full auto.
    /// </summary>
    public bool RunOpaqueDoubts { get; init; }

    private const string OpaqueRuns = "Autonomous mode: runs unattended (code the gate cannot read)";

    public async ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ctx = _context();
        var load = _store.Load();
        if (load.Warning is { } warning)
        {
            PublishOnce(_warnedRuns, ctx, warning);
        }
        if (load.Notice is { } notice)
        {
            PublishOnce(_noticedRuns, ctx, notice);
        }
        var policy = load.Policy;
        var cmd = request.Command;
        var text = request.CommandText ?? string.Join(' ', cmd.Tokens);
        // LTP-074 steps 1-3: privilege, whitelists, denied patterns and the allowlist, in the evaluator.
        var evaluation = CommandEvaluator.Evaluate(cmd.Tokens, policy, ctx.Role, Windows, cmd.IsShellWrapper);
        if (evaluation.Verdict == Verdict.Deny)
        {
            // LTP-058 (Kodemancer override): the elevation guidance is not a denial for LTP-018.
            return evaluation.IsDenial
                ? CommandGateDecision.Deny(evaluation.Reason ?? "denied")
                : CommandGateDecision.Refuse(evaluation.Reason ?? "refused");
        }
        var where = new CommandLocation(request.Root, request.WorkingDirectory, Windows);
        // practice Q7: out-of-root arguments (LTP-054) and whitelist misses (LTP-056/LTP-057) ask the human
        // once, with the reason. No allowlist, proof match, run grant or Full auto may run them; only the judge may
        // clear a benign miss (LTP-084), never an exclusion or an out-of-root fact.
        var humanOnly = cmd.OutsideRoot ?? (evaluation.OnceOnly ? evaluation.Reason : null);
        if (humanOnly is not null)
        {
            return await AskHumanOnlyAsync(ctx, cmd, where, text, humanOnly, policy.Mode, ct).ConfigureAwait(false);
        }
        // LTP-054: a program that resolves inside the workspace (agent-written code) is never Allow.
        if (evaluation.Verdict == Verdict.Allow && policy.Mode != PermissionMode.Ask && !ProgramInsideRoot(cmd.Program, request.Root))
        {
            return CommandGateDecision.Allow;
        }
        var key = AlwaysCriteria.GrantKey(text);
        // LTP-074 a, BLUEPRINT principle 9: the run's proof commands never prompt, by exact grant key only
        // (no glob, no interpreter widening), for the Developer and the Reviewer, never the Architect.
        if (ctx.Role is AgentRole.Developer or AgentRole.Reviewer
            && ctx.ProofCommands.Any(p => !string.IsNullOrWhiteSpace(p) && AlwaysCriteria.GrantKey(p) == key))
        {
            return CommandGateDecision.Allow;
        }
        // LTP-074 b: a "run" grant of this project and run (never overrides denied: checked above).
        if (_broker.HasRunGrant(ctx.ProjectId, ctx.RunId, key))
        {
            return CommandGateDecision.Allow;
        }
        if (policy.Mode == PermissionMode.FullAuto && await AutoApproveAsync(ctx, cmd, where, text, ct).ConfigureAwait(false))
        {
            return CommandGateDecision.Allow;
        }
        return ToDecision(await _broker.RequestAsync(new ApprovalRequest(ctx, text, Windows), ct).ConfigureAwait(false), null);
    }

    /// <summary>
    /// M1-20: a file change under a protected path asks the human once, in every mode. Same rules as the M1-16
    /// once-only asks: no "always", no run grant, never cleared by Full auto or the judge (LTP-084). Deny, Stop or
    /// cancel is a denial (LTP-018). The settings are not read: no allowlist can widen a protected write.
    /// </summary>
    public async ValueTask<WriteGateDecision> CheckWriteAsync(WriteGateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ctx = _context();
        var approval = new ApprovalRequest(ctx, $"{request.Tool} {request.RelativePath}", Windows)
        {
            Reason = request.Reason,
            OnceOnly = true,
            IsFileWrite = true,
        };
        var outcome = await _broker.RequestAsync(approval, ct).ConfigureAwait(false);
        if (outcome.Approved)
        {
            return WriteGateDecision.Allow;
        }
        var message = outcome.Reason is null or ApprovalOutcome.DeniedMessage
            ? ApprovalOutcome.WriteDeniedMessage
            : $"{ApprovalOutcome.WriteDeniedMessage} ({outcome.Reason})";
        return WriteGateDecision.Deny($"{message} The human was asked because of a {request.Reason}.");
    }

    /// <summary>
    /// practice Q7: in Full auto the LTP-084 judge seam may clear a benign whitelist miss (as for LTP-083 doubts);
    /// otherwise the human decides, once. The judge never sees an LTP-081/LTP-082 exclusion nor an out-of-root
    /// argument (LTP-082/LTP-083: facts for the human). The reason rides on the request and on a denial.
    /// </summary>
    private async Task<CommandGateDecision> AskHumanOnlyAsync(
        ApprovalContext ctx, PreparedCommand cmd, CommandLocation where, string text, string reason, PermissionMode mode, CancellationToken ct)
    {
        if (mode == PermissionMode.FullAuto && _judge is not null && cmd.OutsideRoot is null
            && DangerClassifier.Classify(cmd.Tokens, cmd.IsShellWrapper, where).Kind != DangerKind.Excluded)
        {
            var redacted = SecretRedactor.ForEvent(text);
            var task = SecretRedactor.ForEvent(ctx.TaskId);
            var verdict = await _judge.JudgeAsync(redacted, reason, ct).ConfigureAwait(false);
            if (verdict is { Safe: true })
            {
                _events.Publish(new CommandAutoApproved(ctx.ProjectId, ctx.Role, task, redacted, verdict.Reason));
                return CommandGateDecision.Allow;
            }
            _events.Publish(new CommandJudgeRefused(ctx.ProjectId, ctx.Role, task, redacted, verdict?.Reason ?? "the judge gave no verdict"));
        }
        var request = new ApprovalRequest(ctx, text, Windows) { Reason = reason, OnceOnly = true };
        return ToDecision(await _broker.RequestAsync(request, ct).ConfigureAwait(false), reason);
    }

    private static CommandGateDecision ToDecision(ApprovalOutcome outcome, string? why)
    {
        if (outcome.Approved)
        {
            return CommandGateDecision.Allow;
        }
        var message = outcome.Reason is null or ApprovalOutcome.DeniedMessage
            ? ApprovalOutcome.DeniedMessage
            : $"{ApprovalOutcome.DeniedMessage} ({outcome.Reason})";
        return CommandGateDecision.Deny(why is null ? message : $"{message} The human was asked because {why}.",
            outcome.Code ?? CommandGateDecision.ApprovalDenied);
    }

    /// <summary>LTP-080..LTP-085: Full auto runs what is not dangerous and announces it.</summary>
    private async Task<bool> AutoApproveAsync(ApprovalContext ctx, PreparedCommand cmd, CommandLocation where, string text, CancellationToken ct)
    {
        var danger = DangerClassifier.Classify(cmd.Tokens, cmd.IsShellWrapper, where);
        var redacted = SecretRedactor.ForEvent(text);
        var task = SecretRedactor.ForEvent(ctx.TaskId);
        switch (danger.Kind)
        {
            case DangerKind.None:
                _events.Publish(new CommandAutoApproved(ctx.ProjectId, ctx.Role, task, redacted, null));
                return true;
            case DangerKind.Doubt when RunOpaqueDoubts && danger.OpaqueOnly:
                _events.Publish(new CommandAutoApproved(ctx.ProjectId, ctx.Role, task, redacted, $"{OpaqueRuns}: {danger.Reason}"));
                return true;
            case DangerKind.Doubt when _judge is not null:
                var verdict = await _judge.JudgeAsync(redacted, danger.Reason ?? "doubt", ct).ConfigureAwait(false);
                if (verdict is { Safe: true })
                {
                    _events.Publish(new CommandAutoApproved(ctx.ProjectId, ctx.Role, task, redacted, verdict.Reason));
                    return true;
                }
                _events.Publish(new CommandJudgeRefused(ctx.ProjectId, ctx.Role, task, redacted, verdict?.Reason ?? "the judge gave no verdict"));
                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// The resolved program lies under the root, lexically or through links. Fail-closed: a path
    /// that cannot be resolved counts as inside. Without a root only the lexical LTP-054 trust applies.
    /// </summary>
    private bool ProgramInsideRoot(string program, string? root)
    {
        if (root is null)
        {
            return false;
        }
        var ignoreCase = Windows || PathSandbox.IgnoreCase;
        if (PathRules.IsUnder(root, program, ignoreCase))
        {
            return true;
        }
        var real = PathSandbox.Canonicalize(program);
        return !real.TryGetValue(out var realPath) || PathRules.IsUnder(root, realPath, ignoreCase);
    }

    private void PublishOnce(HashSet<string> published, ApprovalContext ctx, string warning)
    {
        bool first;
        lock (_gate)
        {
            first = published.Add(ctx.ProjectId + "\n" + ctx.RunId);
        }
        if (first)
        {
            _events.Publish(new PermissionSettingsWarning(ctx.ProjectId, ctx.RunId, warning));
        }
    }
}

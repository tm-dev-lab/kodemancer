using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Permissions;

/// <summary>
/// The real <see cref="ICommandGate"/>: the LTP-074 pipeline over the pure evaluator, the three
/// modes of BLUEPRINT 4.1 and the approval broker. Structural checks (LTP-053, LTP-054) already
/// ran in <see cref="CommandPreparer"/>; approval wait time is outside the command time limit (LTP-059).
/// </summary>
public sealed class PolicyCommandGate : ICommandGate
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
            return CommandGateDecision.Deny(evaluation.Reason ?? "denied");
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
        var where = new CommandLocation(request.Root, request.WorkingDirectory, Windows);
        if (policy.Mode == PermissionMode.FullAuto && await AutoApproveAsync(ctx, cmd, where, text, ct).ConfigureAwait(false))
        {
            return CommandGateDecision.Allow;
        }
        var outcome = await _broker.RequestAsync(new ApprovalRequest(ctx, text, Windows), ct).ConfigureAwait(false);
        if (outcome.Approved)
        {
            return CommandGateDecision.Allow;
        }
        return CommandGateDecision.Deny(
            outcome.Reason is null or ApprovalOutcome.DeniedMessage
                ? ApprovalOutcome.DeniedMessage
                : $"{ApprovalOutcome.DeniedMessage} ({outcome.Reason})");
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

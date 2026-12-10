using System.Text;
using Kodemancer.Core.Permissions.Shell;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Permissions;

/// <summary>
/// M1-18b composite gate: a PowerShell line is parsed into a <see cref="ShellPlan"/> and every part goes through the
/// existing pipeline. Native parts keep the LTP-053..LTP-058 / LTP-067..LTP-073 checks unchanged (plus the BatBadBut
/// argument checks for <c>.cmd</c>/<c>.bat</c> targets); cmdlets follow <see cref="CmdletTable"/>; redirects are writes;
/// unknown fragments are once-only asks. Any Deny denies the line; Allow needs every part and redirect Allow;
/// otherwise the human gets ONE request listing each part with its reason, and "always" is saved per part.
/// </summary>
public sealed partial class PolicyCommandGate
{
    /// <summary>The shell parser (the PowerShell project); null refuses every shell line.</summary>
    public IShellParser? ShellParser { get; init; }

    public async ValueTask<CommandGateDecision> CheckShellAsync(ShellGateRequest request, CancellationToken ct)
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
        var text = request.Text;
        // LTP-067 steps 1-2.
        if (Encoding.UTF8.GetByteCount(text) > CommandEvaluator.MaxCommandBytes)
        {
            return CommandGateDecision.Deny($"the command is longer than {CommandEvaluator.MaxCommandBytes} bytes (LTP-067)");
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            return CommandGateDecision.Deny("the command is empty (LTP-067)");
        }
        if (ctx.Role == AgentRole.Reviewer)
        {
            return CommandGateDecision.Deny("the Reviewer cannot run commands (LTP-039)");
        }
        if (ShellParser is null)
        {
            return CommandGateDecision.Refuse("no shell parser is available");
        }
        var parsed = ShellParser.Parse(text);
        if (!parsed.TryGetValue(out var plan))
        {
            // Nothing runs on a parse error; a structural refusal, not a denial.
            return CommandGateDecision.Refuse(parsed.Error.Message);
        }
        var scope = new ShellScope(policy, ctx.Role, request.Root, request.WorkingDirectory, Windows);
        var findings = Findings(plan, scope, request);
        // Any Deny denies the line (LTP-067), whatever the order; a counted denial wins over a refusal.
        var stop = findings.FirstOrDefault(f => f.Kind == FindingKind.Deny && f.IsDenial) ?? findings.FirstOrDefault(f => f.Kind == FindingKind.Deny);
        if (stop is not null)
        {
            var reason = $"`{stop.Subject}`: {stop.Reason}";
            return stop.IsDenial ? CommandGateDecision.Deny(reason) : CommandGateDecision.Refuse(reason);
        }
        if (findings.Count == 0)
        {
            return CommandGateDecision.Deny("the command is empty (LTP-067)");
        }
        if (policy.Mode == PermissionMode.FullAuto)
        {
            findings = await AutoShellAsync(ctx, findings, scope, text, ct).ConfigureAwait(false);
        }
        var asks = findings.Where(f => f.Kind == FindingKind.Ask).ToList();
        if (asks.Count == 0)
        {
            AnnounceShellAuto(ctx, findings, text);
            return CommandGateDecision.Allow;
        }
        var onceOnly = asks.Any(a => a.OnceOnly);
        var key = AlwaysCriteria.GrantKey(text);
        if (!onceOnly)
        {
            // LTP-074 a: proof commands by exact grant key on the whole text; LTP-074 b: a run grant for the line.
            if (ctx.Role == AgentRole.Developer && ctx.ProofCommands.Any(p => !string.IsNullOrWhiteSpace(p) && AlwaysCriteria.GrantKey(p) == key))
            {
                return CommandGateDecision.Allow;
            }
            if (_broker.HasRunGrant(ctx.ProjectId, ctx.RunId, key))
            {
                return CommandGateDecision.Allow;
            }
        }
        var summary = string.Join("; ", asks.Select(a => $"`{a.Subject}`: {a.Reason}"));
        var approval = new ApprovalRequest(ctx, text, Windows) { Reason = summary, Parts = asks.Select(a => a.ToApprovalPart()).ToList() };
        return ToDecision(await _broker.RequestAsync(approval, ct).ConfigureAwait(false), onceOnly ? summary : null);
    }

    private List<ShellFinding> Findings(ShellPlan plan, ShellScope scope, ShellGateRequest request)
    {
        var findings = new List<ShellFinding>();
        // LTP-067 step 3: a project denied glob over the whole line.
        var normalized = GlobPattern.NormalizeWhitespace(plan.Text);
        if (scope.Policy.Denied.FirstOrDefault(p => GlobPattern.IsMatch(p, normalized, ignoreCase: true)) is { } wholeDenied)
        {
            findings.Add(ShellFinding.Deny(plan.Text, $"the command matches the denied pattern `{wholeDenied}` (LTP-068)"));
        }
        // Hard denials still apply to the commands inside unknown fragments (`$(sudo x)`, `if (1) { rm -rf / }`).
        foreach (var nested in plan.Unknowns.SelectMany(u => u.Nested))
        {
            var ev = CommandEvaluator.Evaluate(nested, scope.Policy, AgentRole.Developer, Windows);
            if (ev.Verdict == Verdict.Deny)
            {
                findings.Add(new ShellFinding(FindingKind.Deny, string.Join(' ', nested), ev.Reason) { IsDenial = ev.IsDenial });
            }
            else if (ShellPartRules.HardTokens(ShellArguments.HardForms(nested, nested), scope.Policy, string.Join(' ', nested)) is { } hard)
            {
                // Review F-03: `$(Start-Process -FilePath git -ArgumentList 'push --force')` is matched as the started command.
                findings.Add(hard);
            }
        }
        foreach (var part in plan.Parts)
        {
            findings.Add(part.Kind == ShellPartKind.Native ? Native(part, scope, request) : ShellPartRules.Cmdlet(part, scope));
            findings.AddRange(ShellPartRules.Redirects(part, scope));
        }
        foreach (var unknown in plan.Unknowns)
        {
            findings.Add(scope.Role == AgentRole.Architect
                ? ShellFinding.Deny(unknown.Extent.Text, $"{unknown.Reason}; the Architect may run only plain read-only commands (LTP-055)")
                : ShellFinding.HumanOnly(unknown.Extent.Text, unknown.Reason) with { IsFragment = true });
        }
        return findings;
    }

    /// <summary>A native part: the run_command pipeline unchanged (LTP-053, LTP-054, LTP-067..LTP-070).</summary>
    private ShellFinding Native(ShellPart part, ShellScope scope, ShellGateRequest request)
    {
        var tokens = part.Tokens;
        var subject = part.CanonicalText;
        if (part.Name.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase))
        {
            var script = CommandEvaluator.Evaluate(tokens, scope.Policy, scope.Role, Windows, isShellWrapper: true);
            return script.Verdict == Verdict.Deny
                ? new ShellFinding(FindingKind.Deny, subject, script.Reason) { IsDenial = script.IsDenial }
                : ShellFinding.Ask(subject, "a PowerShell script runs arbitrary code; it is never auto-allowed (LTP-070)") with
                {
                    NotAlways = AlwaysDeniedReason.Arbitrary,
                };
        }
        var prepared = CommandPreparer.Prepare(
            tokens, CommandHost.Direct, scope.Root, scope.AbsoluteWorkingDirectory, request.Environment, Windows, request.IsExecutable);
        if (!prepared.TryGetValue(out var cmd))
        {
            return ShellFinding.Refuse(subject, prepared.Error);
        }
        // LTP-053 BatBadBut: cmd.exe re-parses a batch file's arguments.
        if (cmd.IsShellWrapper && PowerShellHost.CheckArguments(tokens) is { } batch)
        {
            return ShellFinding.Refuse(subject, batch);
        }
        var evaluation = CommandEvaluator.Evaluate(tokens, scope.Policy, scope.Role, Windows, cmd.IsShellWrapper);
        if (evaluation.Verdict == Verdict.Deny)
        {
            return new ShellFinding(FindingKind.Deny, subject, evaluation.Reason) { IsDenial = evaluation.IsDenial };
        }
        if ((cmd.OutsideRoot ?? (evaluation.OnceOnly ? evaluation.Reason : null)) is { } humanOnly)
        {
            return ShellFinding.HumanOnly(subject, humanOnly);
        }
        if (part.HasUnknown)
        {
            return ShellFinding.HumanOnly(subject, "some of its arguments are computed at run time");
        }
        if (evaluation.Verdict == Verdict.Allow && scope.Policy.Mode != PermissionMode.Ask && !ProgramInsideRoot(cmd.Program, scope.Root))
        {
            return ShellFinding.Allow(subject);
        }
        return ShellFinding.Ask(subject, $"`{part.Name}` is not on the allowlist") with
        {
            AlwaysCandidate = ShellPartRules.IsAlwaysCandidate(tokens) && !cmd.IsShellWrapper,
            NotAlways = cmd.IsShellWrapper || CommandLists.IsWrapperCommand(tokens) ? AlwaysDeniedReason.Arbitrary : AlwaysDeniedReason.Operators,
            AutoCandidate = cmd,
        };
    }

    /// <summary>LTP-080..LTP-084 per native part: not dangerous runs, a doubt goes to the judge; everything else stays an ask.</summary>
    private async Task<List<ShellFinding>> AutoShellAsync(ApprovalContext ctx, List<ShellFinding> findings, ShellScope scope, string text, CancellationToken ct)
    {
        var result = new List<ShellFinding>(findings.Count);
        var where = new CommandLocation(scope.Root, scope.WorkingDirectory, Windows);
        foreach (var f in findings)
        {
            if (f.Kind != FindingKind.Ask || f.OnceOnly || f.AutoCandidate is not { } cmd)
            {
                result.Add(f);
                continue;
            }
            var danger = DangerClassifier.Classify(cmd.Tokens, cmd.IsShellWrapper, where);
            if (danger.Kind == DangerKind.None)
            {
                result.Add(ShellFinding.Allow(f.Subject) with { Auto = true });
                continue;
            }
            if (danger.Kind == DangerKind.Doubt && _judge is not null)
            {
                var redacted = SecretRedactor.ForEvent(text);
                var verdict = await _judge.JudgeAsync(redacted, danger.Reason ?? "doubt", ct).ConfigureAwait(false);
                if (verdict is { Safe: true })
                {
                    result.Add(ShellFinding.Allow(f.Subject) with { Auto = true, JudgeReason = verdict.Reason });
                    continue;
                }
                _events.Publish(new CommandJudgeRefused(
                    ctx.ProjectId, ctx.Role, SecretRedactor.ForEvent(ctx.TaskId), redacted, verdict?.Reason ?? "the judge gave no verdict"));
            }
            result.Add(f);
        }
        return result;
    }

    /// <summary>LTP-085: a line Full auto cleared without the human is announced once.</summary>
    private void AnnounceShellAuto(ApprovalContext ctx, List<ShellFinding> findings, string text)
    {
        if (!findings.Any(f => f.Auto))
        {
            return;
        }
        var reasons = findings.Where(f => f.JudgeReason is not null).Select(f => f.JudgeReason!).ToList();
        _events.Publish(new CommandAutoApproved(
            ctx.ProjectId, ctx.Role, SecretRedactor.ForEvent(ctx.TaskId), SecretRedactor.ForEvent(text), reasons.Count == 0 ? null : string.Join("; ", reasons)));
    }
}

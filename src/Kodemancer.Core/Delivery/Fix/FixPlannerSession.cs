using System.Globalization;
using System.Text;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Fix;

/// <summary>One call of the fix planner: a new planning or a resumed one (no change), or a change to the proposal ("Ask for changes").</summary>
public sealed record FixPlanRequest(string SpecId, string? Change = null);

/// <summary>
/// M3-33 (owner, 2026-12-11): plans a fix for a feature the final check held because a goal was not met. Unlike the planner
/// (M2-16), which refuses a spec with delivery state, it works on a held feature only: it reads the finished work (a scratch
/// worktree on the feature's branch, always removed, like the final check's), never changes <c>spec.md</c> or a task file, and
/// proposes one small fix through <see cref="WriteFixTool"/>, saved in <c>state/&lt;spec&gt;.fixplan.json</c> with its
/// explanation. Approval is the runner's (<see cref="DeliveryRunner.ApproveFix"/>). Spend is logged against the feature
/// (<c>fix_planner</c>). Results, never exceptions.
/// </summary>
public sealed class FixPlannerSession(GitRepository main, WorktreeLayout layout, GitIdentity identity, Func<Tier, Result<ResolvedModel, BindingError>> resolve,
    PlannerOptions? options = null)
{
    /// <summary>The scratch worktree's reserved id (like the final check's <c>final-verify</c>).</summary>
    public const string ScratchId = "fix-plan";

    public const string SpendRole = "fix_planner";

    private readonly PlannerOptions _options = options ?? new();

    public async Task<PlannerOutcome> RunAsync(FixPlanRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!DeliveryIds.IsValid(request.SpecId))
            return Failed(DeliveryCodes.InvalidId, $"spec id '{request.SpecId}' is not valid (DLV-007)");
        var repo = main.WorkingDirectory ?? main.OpenedPath;
        var paths = new DeliveryPaths(repo);
        var feature = FixFeature.Load(main, paths, request.SpecId);
        if (!feature.TryGetValue(out var f))
            return Failed(feature.Error.Code, feature.Error.Detail);
        var store = new FixPlanStore(paths, request.SpecId);
        var loaded = store.Load();
        if (!loaded.TryGetValue(out var stored))
            return Failed(loaded.Error.Code, loaded.Error.Detail);
        var round = f.State.Fixes.Count + 1;
        var plan = stored is { Approved: false } s && s.Round == round ? s : FixPlanState.Start(request.SpecId, round);
        if (request.Change is { } change && !string.IsNullOrWhiteSpace(change))
        {
            if (plan.Draft is null)
                return Failed(PlannerCodes.ChangeNotNow, $"`{request.SpecId}` has no proposed fix to change yet");
            plan = plan with { Changes = [.. plan.Changes, Redact(change.Trim())] };
        }
        else if (plan.Draft is not null && stored == plan)
            return new PlannerOutcome(PlannerEnd.Planned, "planned"); // resumed with a proposal on disk: nothing to do
        if (store.Save(plan) is { } notSaved)
            return Failed(notSaved.Code, notSaved.Detail);

        var resolved = resolve(ModelConfig.DefaultTier(AgentFunction.Plan)); // Deep, as the planner (RPL-012)
        if (!resolved.TryGetValue(out var model))
            return Failed(PlannerCodes.PlannerUnavailable, $"{resolved.Error.Code}: {resolved.Error.Subject}");
        if (TaskWorktrees.RemoveScratch(main, layout, request.SpecId, ScratchId) is { IsSuccess: false } stale)
            return Failed(stale.Error.Code, stale.Error.ToString());
        var created = TaskWorktrees.CreateOrAttach(main, layout, request.SpecId, ScratchId, f.Tip, identity);
        if (!created.TryGetValue(out var scratch))
            return Failed(created.Error.Code, created.Error.ToString());
        try
        {
            return await PlanAsync(paths, store, plan, f, scratch.Path, model, ct).ConfigureAwait(false);
        }
        finally
        {
            TaskWorktrees.RemoveScratch(main, layout, request.SpecId, ScratchId); // a leftover is removed by the next call
        }
    }

    private async Task<PlannerOutcome> PlanAsync(DeliveryPaths paths, FixPlanStore store, FixPlanState plan, FixFeature f, string workspace,
        ResolvedModel model, CancellationToken ct)
    {
        var repo = Path.GetDirectoryName(paths.Root)!;
        List<ChatMessage> opening = [ChatMessage.System(FixPlannerPrompt.Text), ChatMessage.User(Redact(Brief(repo, f, plan)))];
        var sessionId = $"fix-planner:{plan.SpecId}:{plan.Round}:{plan.Turns}";
        var applied = model.Apply(new AgentLoopOptions
        {
            Role = AgentRole.Architect,
            Model = model.Model,
            MaxSteps = _options.MaxSteps,
            Budget = _options.Budget,
            SessionId = sessionId,
            CacheKey = PromptCacheKey.For(repo, sessionId, opening),
            OnEvent = _options.OnEvent,
        });
        if (!applied.TryGetValue(out var loopOptions))
            return Failed(PlannerCodes.PlannerUnavailable, $"{applied.Error.Code}: {applied.Error.Subject}");
        var events = new EventGuard(_options.Events);
        var spending = new SpendingBackend(model.Backend, paths.SpendFile(plan.SpecId), usage => new SpendEntry(_options.Clock(), plan.SpecId, null,
            SpendRole, model.ConnectionId, model.Model, usage.PromptTokens, usage.CompletionTokens, loopOptions.Pricer?.Invoke(usage).Amount ?? 0m),
            e => events.Publish(SpendAppended.From(e)));
        var write = new WriteFixTool(f.TakenIds, f.FileIds, f.Check) { Inherited = f.InheritedSetup };
        var turn = new PlannerTurns(spending, new ToolRegistry([new ReadFileTool(), new ListDirTool(), new SearchTool(), write]), workspace, loopOptions,
            _options.Budget, opening);
        var loop = await turn.RunAsync(null, ct).ConfigureAwait(false);
        plan = plan with { Turns = plan.Turns + 1, Usd = plan.Usd + turn.Cost.Amount, Draft = write.Latest ?? plan.Draft };
        var outcome = loop switch
        {
            LoopOutcome.BudgetExceeded => new PlannerOutcome(PlannerEnd.BudgetExceeded, loop.StopCode),
            LoopOutcome.Cancelled => new PlannerOutcome(PlannerEnd.Cancelled, loop.StopCode),
            LoopOutcome.Final or LoopOutcome.Exhausted when write.Latest is not null => new PlannerOutcome(PlannerEnd.Planned, "planned"),
            LoopOutcome.Final or LoopOutcome.Exhausted => new PlannerOutcome(PlannerEnd.PlanHasErrors, FixCodes.Missing) { Detail = "the AI ended without proposing a fix" },
            _ => new PlannerOutcome(PlannerEnd.Failed, PlannerCodes.PlannerStopped) { Detail = loop.StopCode },
        };
        outcome = outcome with { Usage = turn.Usage, Cost = turn.Cost, SpendError = spending.Error };
        return store.Save(plan) is { } error ? outcome with { End = PlannerEnd.Failed, Code = error.Code, Detail = error.Detail } : outcome;
    }

    /// <summary>RPL-036-style opening: the feature's facts from the app, then the changes asked and the current proposal.</summary>
    internal static string Brief(string repoRoot, FixFeature f, FixPlanState plan)
    {
        var b = new StringBuilder("## The feature on hold (from the app)\n");
        b.Append("- Feature: ").Append(f.Spec.Title).Append(" (").Append(f.State.SpecId).Append(")\n");
        b.Append("- Its goals:\n").AppendJoin("", f.Spec.GlobalCriteria.Select(g => $"  - {g.Ref}: {g.Text}\n"));
        b.Append("- Its tasks, all built, reviewed and part of the finished work:\n").AppendJoin("", f.Tasks.Select(t => $"  - {t.Id}: {t.Title} (scope: {string.Join(", ", t.Scope)})\n"));
        var context = FixContext.Of(f.State);
        b.Append("- What the final check found on the finished work:\n");
        foreach (var c in context.Unmet)
            b.Append(CultureInfo.InvariantCulture, $"  - Not met: {c.Ref}: {c.Text}{(c.Evidence is { } e ? $" The reviewer saw: {e}" : "")}\n");
        foreach (var p in f.State.Final?.Proofs.Where(p => p.ExitCode is not 0) ?? [])
            b.Append(CultureInfo.InvariantCulture, $"  - A test failed: `{p.Command}` (exit {p.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "none"})\n    {p.OutputTail.ReplaceLineEndings("\n    ")}\n");
        if (context.Unmet.Count == 0 && context.FailedTests.Count == 0)
            b.AppendJoin("", (f.State.Final?.Unmet ?? []).Select(u => $"  - Not met: {u}\n"));
        b.Append("- Automatic fix: ").Append(f.State.Final switch
        {
            { Fix: { } fix, ConfirmedBy: not null } => $"{fix.Id} was built and did not make the goals hold",
            { Fix: not null } => "one was proposed and the person declined it",
            _ => "none was tried",
        }).Append('\n');
        if (f.State.Fixes.Count > 0)
            b.Append("- Earlier planned fixes that did not make every goal hold: ").AppendJoin("; ", f.State.Fixes.Select(r => $"{r.Title} ({string.Join(", ", r.TaskIds)})")).Append('\n');
        b.Append(Intake.ProfileBrief.Render(repoRoot));
        if (plan.Changes.Count > 0)
        {
            b.Append("\n## Changes the person asked for (oldest first; propose the whole fix again with write_fix to apply them)\n");
            foreach (var change in plan.Changes)
                b.Append("- ").Append(change.ReplaceLineEndings(" ")).Append('\n');
        }
        if (plan.Draft is { } d)
        {
            b.Append("\n## Your current proposal\n- Title: ").Append(d.Title).Append('\n');
            foreach (var t in d.Tasks)
                b.Append("- Task file:\n").Append(t.Content);
        }
        return b.ToString();
    }

    private static PlannerOutcome Failed(string code, string detail) => new(PlannerEnd.Failed, code) { Detail = detail };

    private static string Redact(string text) => ProofRunner.RedactOrWithhold(SecretRedactor.Redact, text);
}

/// <summary>
/// M3-33: a feature on hold, as a fix is planned and approved for it: its state (held because a goal was not met), its spec and
/// task files from the checkout, its branch tip, and the ids and check a fix's tasks must fit. A task file with no task state
/// is the leftover of an interrupted approval (killed after its files were written, before the state save): it is not one of
/// the feature's tasks (<see cref="Leftovers"/>), so it is left out of the ids, the dependencies and the brief, and the next
/// approval removes it from <c>tasks/</c> and from the branch.
/// </summary>
public sealed record FixFeature(SpecState State, SpecDocument Spec, IReadOnlyList<TaskDocument> Tasks, string Tip)
{
    /// <summary>The ids of task files in the checkout that have no task state (an interrupted approval's).</summary>
    public IReadOnlyList<string> Leftovers { get; init; } = [];

    /// <summary>Every id the feature uses: its task files, and a final-fix task that lives only in its state.</summary>
    public IReadOnlyList<string> TakenIds => [.. State.Tasks.Select(t => t.TaskId).Union(Tasks.Select(t => t.Id), StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// M3-22a (review F-01): the setup a fix task gets when its planner gives none: the distinct union of the feature's tasks'
    /// setup and inputs, as the final check runs it (<see cref="Runner.FinalVerification"/>).
    /// </summary>
    public FixSetup InheritedSetup => new(
        [.. Tasks.SelectMany(t => t.Setup).Distinct(StringComparer.Ordinal)],
        [.. Tasks.SelectMany(t => t.SetupInputs).Distinct(StringComparer.Ordinal)])
    {
        Skills = [.. Tasks.SelectMany(t => t.Skills).Distinct(StringComparer.Ordinal)], // M3-22k: the fix gets the feature's skills
    };

    /// <summary>The ids of its task files, which a fix task depends on.</summary>
    public IReadOnlyList<string> FileIds => [.. Tasks.Select(t => t.Id)];

    /// <summary>The plan check (M2-05) on the feature's tasks plus the fix's (the state-only final-fix task included, so ids stay unique).</summary>
    public PlanReport Check(IReadOnlyList<TaskDocument> fix)
    {
        var all = Tasks.ToList();
        if (State.Final?.Fix is { } auto && State.Tasks.Any(t => t.TaskId == auto.Id) && all.All(t => t.Id != auto.Id))
            all.Add(auto.ToDocument());
        return PlanCheck.Run(Spec, new TaskSet([.. all, .. fix], []));
    }

    /// <summary>
    /// The held feature, or a coded refusal: <see cref="FixCodes.NotHeld"/> unless it is completed and held because a goal was not
    /// met (<see cref="HandoffCodes.HeldNotProven"/>); a final check that could not run has nothing to fix yet.
    /// </summary>
    public static Result<FixFeature, DeliveryError> Load(GitRepository main, DeliveryPaths paths, string specId)
    {
        ArgumentNullException.ThrowIfNull(main);
        ArgumentNullException.ThrowIfNull(paths);
        var loaded = new StateStore(paths).Load(specId);
        if (!loaded.TryGetValue(out var snapshot))
            return loaded.Error;
        if (snapshot.State is not { Status: SpecStatus.Completed } state || HeldHandoff.CodeForFeature(state) != HandoffCodes.HeldNotProven)
            return new DeliveryError(FixCodes.NotHeld, $"`{specId}` is not on hold for an unmet goal, so there is no fix to plan");
        try
        {
            var spec = SpecDocument.Parse(File.ReadAllText(paths.SpecFile(specId), Encoding.UTF8));
            if (!spec.TryGetValue(out var doc))
                return spec.Error;
            var dir = paths.TasksDir(specId);
            var files = Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*.md").Order(StringComparer.Ordinal).Select(p => (Path.GetFileName(p), File.ReadAllText(p, Encoding.UTF8))).ToList()
                : [];
            var known = state.Tasks.Select(t => t.TaskId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var leftovers = files.Select(f => Path.GetFileNameWithoutExtension(f.Item1)).Where(id => !known.Contains(id)).ToList();
            var tasks = TaskSet.Parse(files.Where(f => known.Contains(Path.GetFileNameWithoutExtension(f.Item1))));
            if (tasks.Problems.Count > 0)
                return new DeliveryError(tasks.Problems[0].Error.Code, $"{tasks.Problems[0].FileName}: {tasks.Problems[0].Error.Detail}");
            var tip = GitRefs.Tip(main, "refs/heads/" + WorktreeLayout.IntegrationBranch(specId)).TryGetValue(out var t) ? t : null;
            if (tip is null)
                return new DeliveryError(Integration.IntegrationCodes.BaseMissing, $"the branch {WorktreeLayout.IntegrationBranch(specId)} cannot be read");
            return new FixFeature(state, doc, tasks.Tasks, tip) { Leftovers = leftovers };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }
}

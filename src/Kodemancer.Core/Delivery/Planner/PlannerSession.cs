using System.Text;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Planner;

/// <summary>
/// One planning call. <paramref name="Answers"/> answer the questions of an earlier call; <paramref name="Decide"/>
/// takes every recommended option instead (RPL-033 <c>--decide</c>). On resume the stored request is used; a different
/// new request while questions are pending is reported (<see cref="PlannerCodes.PendingQuestions"/>), never silently dropped
/// (M3-25). <paramref name="Restart"/> discards the pending planning (state and draft) of this spec first; never an approved one.
/// <paramref name="Change"/> (M3-14, "Ask for changes") is a change to a written plan, or to a draft that failed its checks:
/// it is kept (redacted) with the earlier ones and the planner rewrites the plan; refused while questions wait.
/// </summary>
public sealed record PlannerRequest(string RepoRoot, string SpecId, string UserRequest, IReadOnlyList<PlanAnswer>? Answers = null, bool Decide = false,
    bool Restart = false, string? Change = null);

public sealed record PlannerOptions
{
    /// <summary>Null keeps the role default (LTP-001).</summary>
    public int? MaxSteps { get; init; }

    /// <summary>Cap for the whole planning call, correction included.</summary>
    public RunBudget? Budget { get; init; }

    public Action<LoopEvent>? OnEvent { get; init; }

    public Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.UtcNow;

    /// <summary>M2-17 (Q11): the one plan-review pass, null = off (default until M2-21 shows a gain). Nothing runs or is spent when off.</summary>
    public PlanReviewer? PlanReview { get; init; }

    /// <summary>
    /// M3-03: questions raised and answered (needs you, no task), the checked plan (spec status Draft, as spec.md holds it: approval comes next) and spend.
    /// A listener that throws is traced and never breaks the planning.
    /// </summary>
    public IDeliveryEvents Events { get; init; } = NoDeliveryEvents.Instance;
}

public enum PlannerEnd
{
    /// <summary>The plan on disk passed the checks; approval is the caller's (<see cref="PlanApproval"/>).</summary>
    Planned,

    /// <summary>Questions for the human (RPL-033); the next call brings the answers.</summary>
    NeedsYou,

    /// <summary>Plan check errors remain after the one in-turn correction (RPL-030): no approval.</summary>
    PlanHasErrors,

    BudgetExceeded,
    Cancelled,
    Failed,
}

public sealed record PlannerOutcome(PlannerEnd End, string Code)
{
    public PlanReport? Report { get; init; }

    public IReadOnlyList<PlanQuestion> Questions { get; init; } = [];

    public IReadOnlyList<PlanIssue> Errors { get; init; } = [];

    public string? Detail { get; init; }

    public Usage Usage { get; init; } = Usage.Zero;

    public UsdCost Cost { get; init; } = UsdCost.Zero;

    public DeliveryError? SpendError { get; init; }

    /// <summary>M2-17 advisory issues, shown at approval; null when the review is off or did not run. Never blocks.</summary>
    public PlanReviewResult? Review { get; init; }
}

/// <summary>Stable codes of the planner.</summary>
public static class PlannerCodes
{
    public const string QuestionInvalid = "question_invalid";
    public const string AnswerInvalid = "answer_invalid";
    public const string PlanInvalid = "plan_invalid";
    public const string PlanPathRefused = "plan_path_refused";
    public const string SkillUnused = "skill_unused";
    public const string PlanMissing = "plan_missing";
    public const string SpecInDelivery = "spec_in_delivery";
    public const string PlannerUnavailable = "planner_unavailable";
    public const string PlannerStopped = "planner_stopped";

    /// <summary>M3-25: a new request came while the earlier request's questions wait; nothing ran.</summary>
    public const string PendingQuestions = "planning_pending";

    /// <summary>M3-25: <c>--restart</c> on a spec that is already approved (it has delivery state).</summary>
    public const string RestartApproved = "restart_refused_approved";

    /// <summary>M3-25 review F-02: <c>--restart</c> without a request; refused before anything is discarded.</summary>
    public const string RestartNeedsRequest = "restart_needs_request";

    /// <summary>M3-25 review F-02: <c>--restart</c> with answers or <c>--decide</c>; refused before anything is discarded.</summary>
    public const string RestartWithAnswer = "restart_with_answer";

    /// <summary>M3-14: a change was asked while the planner's questions wait for answers, or with nothing planned yet; nothing ran.</summary>
    public const string ChangeNotNow = "change_not_now";
}

/// <summary>
/// M2-16: a thin session over the agent loop on the Deep tier (RPL-012). Read-only tools plus <c>write_plan</c> and, while
/// the spec has no questions yet, <c>ask_questions</c>; no <c>run_command</c> (RPL-002). Each turn opens with the app's
/// snapshot (RPL-036) and is saved to the planner state for resume. After the turn the plan on disk goes through
/// <see cref="PlanCheck"/>; errors get one in-turn correction (RPL-030), a new loop over the same history.
/// </summary>
public sealed class PlannerSession(Func<Tier, Result<ResolvedModel, BindingError>> resolve, PlannerOptions? options = null)
{
    private readonly PlannerOptions _options = options ?? new();
    private readonly EventGuard _events = new((options ?? new()).Events);

    public async Task<PlannerOutcome> RunAsync(PlannerRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!DeliveryIds.IsValid(request.SpecId))
            return Failed(DeliveryCodes.InvalidId, $"spec id '{request.SpecId}' is not valid (DLV-007)");
        // M3-25 review F-02: a restart discards the draft, so a request that cannot be planned is refused first.
        if (request.Restart && (request.Answers is not null || request.Decide))
            return Failed(PlannerCodes.RestartWithAnswer,
                "--restart starts over with a new request; it cannot take answers or --decide (answer without --restart, or restart without answers)");
        if (request.Restart && string.IsNullOrWhiteSpace(request.UserRequest))
            return Failed(PlannerCodes.RestartNeedsRequest, $"--restart needs the new request for `{request.SpecId}`; nothing was discarded");
        var paths = new DeliveryPaths(request.RepoRoot);
        var delivery = new StateStore(paths).Load(request.SpecId);
        if (!delivery.TryGetValue(out var existing))
            return Failed(delivery.Error.Code, delivery.Error.Detail);
        if (existing.State is not null && request.Restart)
            return Failed(PlannerCodes.RestartApproved, $"`{request.SpecId}` is already approved; its planning cannot be restarted");
        if (existing.State is not null)
            return Failed(PlannerCodes.SpecInDelivery, $"`{request.SpecId}` already has delivery state; it is not re-planned (RPL-002)");
        if (request.Restart && Discard(paths, request.SpecId) is { } notDiscarded)
            return Failed(notDiscarded.Code, notDiscarded.Detail);
        var store = new PlannerStore(paths, request.SpecId);
        var loaded = store.Load();
        if (!loaded.TryGetValue(out var stored))
            return Failed(loaded.Error.Code, loaded.Error.Detail);
        if (stored is null && Directory.Exists(paths.SpecDir(request.SpecId)) && Directory.EnumerateFileSystemEntries(paths.SpecDir(request.SpecId)).Any())
            return Failed(ApprovalCodes.SpecFolderExists, $"`{request.SpecId}` already has a spec folder the planner did not write; it is not overwritten");
        var state = stored ?? PlannerState.Start(request.SpecId, Redact(request.UserRequest));
        if (request.Change is { } change && !string.IsNullOrWhiteSpace(change))
        {
            // M3-14: the questions come first; a change needs a planning already started (never a new request in disguise).
            if (stored is null || state.Phase == PlannerPhase.AwaitingAnswers || request.Answers is not null || request.Decide)
                return Failed(PlannerCodes.ChangeNotNow, $"`{request.SpecId}` cannot take a change now: answer its questions first, or start planning");
            state = state with { Phase = PlannerPhase.Planning, Changes = [.. state.Changes, Redact(change.Trim())] };
        }

        if (state.Phase == PlannerPhase.AwaitingAnswers)
        {
            var answers = request.Decide ? PlanQuestions.Decide(state.Questions) : request.Answers;
            if (answers is null && !string.IsNullOrWhiteSpace(request.UserRequest)
                && !string.Equals(Redact(request.UserRequest).Trim(), state.Request.Trim(), StringComparison.Ordinal))
                return new(PlannerEnd.NeedsYou, PlannerCodes.PendingQuestions)
                {
                    Questions = state.Questions,
                    Detail = $"`{request.SpecId}` has {state.Questions.Count} pending question(s) from an earlier request; the new request was not used",
                };
            if (answers is null)
                return new(PlannerEnd.NeedsYou, "questions") { Questions = state.Questions };
            if (PlanQuestions.Validate(state.Questions, answers) is { } invalid)
                return new(PlannerEnd.NeedsYou, invalid.Code) { Questions = state.Questions, Detail = invalid.Detail };
            state = state with { Phase = PlannerPhase.Planning, Answers = answers.Select(a => a with { Note = a.Note is null ? null : Redact(a.Note), Own = a.Own is null ? null : Redact(a.Own) }).ToList() };
            if (store.Save(state) is { } notAnswered)
                return Failed(notAnswered.Code, notAnswered.Detail);
            _events.Publish(new NeedsYouCleared(request.SpecId, null, NeedsYouKind.Question, DeliveryEventCodes.Questions));
        }
        else if (state.Phase == PlannerPhase.Checked)
        {
            return Check(paths, request.SpecId) is { } done && done.CanApprove
                ? new(PlannerEnd.Planned, "planned") { Report = done }
                : await PlanAsync(paths, store, state with { Phase = PlannerPhase.Planning }, ct).ConfigureAwait(false);
        }
        var ignore = paths.EnsureGitIgnore();
        if (!ignore.IsSuccess)
            return Failed(ignore.Error.Code, ignore.Error.Detail);
        return await PlanAsync(paths, store, state, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// M3-25 restart: removes the planner state and, when the planner wrote it (state present), the draft spec folder.
    /// A folder the planner did not write is left alone (the later check refuses it).
    /// </summary>
    private static DeliveryError? Discard(DeliveryPaths paths, string specId)
    {
        try
        {
            var file = paths.PlannerFile(specId);
            if (!File.Exists(file))
                return null;
            var dir = paths.SpecDir(specId);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
            File.Delete(file);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    private async Task<PlannerOutcome> PlanAsync(DeliveryPaths paths, PlannerStore store, PlannerState state, CancellationToken ct)
    {
        if (store.Save(state) is { } saveError)
            return Failed(saveError.Code, saveError.Detail);
        var resolved = resolve(ModelConfig.DefaultTier(AgentFunction.Plan)); // Deep (RPL-012)
        if (!resolved.TryGetValue(out var model))
            return Failed(PlannerCodes.PlannerUnavailable, $"{resolved.Error.Code}: {resolved.Error.Subject}");
        var repo = Path.GetDirectoryName(paths.Root)!;
        string snapshot;
        try
        {
            snapshot = PlannerSnapshot.Render(repo, state, File.Exists(paths.SpecFile(state.SpecId)) ? Check(paths, state.SpecId).Errors : []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(DeliveryCodes.IoError, ex.Message);
        }
        List<ChatMessage> opening = [ChatMessage.System(PlannerPrompt.Full), ChatMessage.User(Redact(snapshot))];
        var sessionId = $"planner:{state.SpecId}:{state.Turns}";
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
        var spending = new SpendingBackend(model.Backend, paths.SpendFile(state.SpecId), usage => new SpendEntry(_options.Clock(), state.SpecId, null,
            "planner", model.ConnectionId, model.Model, usage.PromptTokens, usage.CompletionTokens, loopOptions.Pricer?.Invoke(usage).Amount ?? 0m),
            e => _events.Publish(SpendAppended.From(e)));
        var write = new WritePlanTool(state.SpecId);
        var ask = new AskQuestionsTool();
        ITool[] tools = state.Questions.Count == 0
            ? [new ReadFileTool(), new ListDirTool(), new SearchTool(), write, ask]
            : [new ReadFileTool(), new ListDirTool(), new SearchTool(), write];
        var turn = new PlannerTurns(spending, new ToolRegistry(tools), repo, loopOptions, _options.Budget, opening);

        var loop = await turn.RunAsync(null, ct).ConfigureAwait(false);
        state = state with { Turns = state.Turns + 1 };
        if (ask.Latest is { } questions)
        {
            // RPL-033: questions come before the first plan; a draft written in the same turn stays on disk for the next one.
            state = state with { Phase = PlannerPhase.AwaitingAnswers, Questions = questions };
            var asked = Saved(store, state, new(PlannerEnd.NeedsYou, DeliveryEventCodes.Questions) { Questions = questions }, turn, spending);
            if (asked.End == PlannerEnd.NeedsYou)
                _events.Publish(new NeedsYouRaised(state.SpecId, null, NeedsYouKind.Question, DeliveryEventCodes.Questions));
            return asked;
        }
        if (Stopped(loop) is { } stopped)
            return Saved(store, state, stopped, turn, spending);
        var report = Check(paths, state.SpecId);
        // RPL-030: one correction per planning call; M3-36 (owner, 2026-12-11): a plan still with problems gets one automatic retry
        // before the person sees them. Both run in the same conversation and within the same budget (the turn carries what is
        // left); the planner is already on Deep, the strongest tier, so the retry has no stronger model to move to. A later call
        // starts from the snapshot, which lists what still fails.
        // M3-22c: real scope gaps (RPL-030's scope finding, the ignored output already left out) join the first correction, so a
        // plan the planner can fix reaches the person without them; they never cost a second turn and never block (RPL-031).
        for (var round = 0; round < Corrections && (!report.CanApprove || (round == 0 && ScopeGaps(report).Count > 0)); round++)
        {
            if (store.Save(state) is { } error)
                return Failed(error.Code, error.Detail);
            loop = await turn.RunAsync(Redact(Correction(report.Errors, ScopeGaps(report))), ct).ConfigureAwait(false);
            state = state with { Turns = state.Turns + 1 };
            if (Stopped(loop) is { } again)
                return Saved(store, state, again, turn, spending);
            report = Check(paths, state.SpecId);
        }
        var outcome = report.CanApprove
            ? new PlannerOutcome(PlannerEnd.Planned, "planned") { Report = report }
            : new PlannerOutcome(PlannerEnd.PlanHasErrors, ApprovalCodes.PlanHasErrors) { Report = report, Errors = report.Errors };
        var saved = Saved(store, state with { Phase = report.CanApprove ? PlannerPhase.Checked : PlannerPhase.Planning }, outcome, turn, spending);
        if (saved.End == PlannerEnd.Planned)
            _events.Publish(new SpecStatusChanged(state.SpecId, SpecStatus.Draft)); // the checked plan as spec.md holds it; approval comes next
        if (saved.End != PlannerEnd.Planned || _options.PlanReview is not { } reviewer)
            return saved;
        // Q11: one pass, no rounds; the planner is not re-run and the issues never change the outcome.
        var review = await reviewer.RunAsync(paths, state.SpecId, model.Tier, _options.Clock, ct).ConfigureAwait(false);
        return saved with { Review = review, SpendError = saved.SpendError ?? review.SpendError, Usage = saved.Usage + review.Usage, Cost = saved.Cost + review.Cost };
    }

    /// <summary>RPL-030's in-turn correction plus M3-36's one automatic retry, before a plan with problems reaches the person.</summary>
    internal const int Corrections = 2;

    /// <summary>The plan on disk through the M2-05 checks; a missing or unreadable spec is a <c>plan_missing</c> error.</summary>
    internal static PlanReport Check(DeliveryPaths paths, string specId)
    {
        try
        {
            var specFile = paths.SpecFile(specId);
            if (!File.Exists(specFile))
                return Missing("spec.md is not written; call write_plan with the whole plan");
            var spec = SpecDocument.Parse(File.ReadAllText(specFile, Encoding.UTF8));
            if (!spec.TryGetValue(out var doc))
                return Missing($"spec.md: {spec.Error}");
            var dir = paths.TasksDir(specId);
            var files = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.md").Order(StringComparer.Ordinal).Select(f => (Path.GetFileName(f), File.ReadAllText(f, Encoding.UTF8))) : [];
            var tasks = TaskSet.Parse(files.ToList());
            // M3-22k: a skill no task can get (not proposed, not in the project) or a change over an edited project skill is an error.
            return Skills.SkillPlan.Resolve(paths, specId, tasks.Tasks, promote: true)
                .AddTo(PlanCheck.Run(doc, tasks, IgnoredPaths.ForRepository(Path.GetDirectoryName(paths.Root)!)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Missing($"the plan could not be read: {ex.Message}");
        }

        static PlanReport Missing(string detail) => new([], [new(PlannerCodes.PlanMissing, detail)], []);
    }

    /// <summary>RPL-030: the scope findings the planner is asked to fix (M3-22c); other warnings never cost a turn (RPL-031).</summary>
    internal static IReadOnlyList<PlanIssue> ScopeGaps(PlanReport report) => [.. report.Warnings.Where(w => w.Code == PlanCodes.ScopeCite)];

    /// <summary>RPL-030: the single correction message, listing the coded errors and, M3-22c, the paths cited outside a task's scope.</summary>
    internal static string Correction(IReadOnlyList<PlanIssue> errors, IReadOnlyList<PlanIssue>? scope = null)
    {
        var text = new StringBuilder();
        if (errors.Count > 0)
            text.Append("The app's plan check found these errors. Fix them and call write_plan once more with the whole plan:\n")
                .AppendJoin('\n', errors.Select(e => $"- {e.Code}: {e.Detail}"));
        if (scope is { Count: > 0 })
        {
            if (text.Length > 0)
                text.Append("\n\n");
            text.Append(errors.Count > 0 ? "Also, these" : "The app's plan check found these")
                .Append(" paths cited outside their task's scope. For each, add it to that task's scope if the task changes it, ")
                .Append("or reword the criterion so it does not name a file the task does not change; then call write_plan once more with the whole plan:\n")
                .AppendJoin('\n', scope.Select(e => $"- {e.Code}: {e.Detail}"));
        }
        return text.ToString();
    }

    private static PlannerOutcome? Stopped(LoopOutcome outcome) => outcome switch
    {
        LoopOutcome.Final or LoopOutcome.Exhausted => null,
        LoopOutcome.BudgetExceeded => new(PlannerEnd.BudgetExceeded, outcome.StopCode),
        LoopOutcome.Cancelled => new(PlannerEnd.Cancelled, outcome.StopCode),
        _ => new(PlannerEnd.Failed, PlannerCodes.PlannerStopped) { Detail = outcome.StopCode },
    };

    private static PlannerOutcome Saved(PlannerStore store, PlannerState state, PlannerOutcome outcome, PlannerTurns turn, SpendingBackend spending)
    {
        var withCost = outcome with { Usage = turn.Usage, Cost = turn.Cost, SpendError = spending.Error };
        return store.Save(state) is { } error ? withCost with { End = PlannerEnd.Failed, Code = error.Code, Detail = error.Detail } : withCost;
    }

    private static PlannerOutcome Failed(string code, string detail) => new(PlannerEnd.Failed, code) { Detail = detail };

    private static string Redact(string text) => ProofRunner.RedactOrWithhold(SecretRedactor.Redact, text);
}

/// <summary>
/// The planner conversation: the correction is a new loop over the history so far plus one user message, with the
/// budget that is left; usage and cost add up. The loop's outcome is returned as is (an exhausted planner has no text).
/// </summary>
internal sealed class PlannerTurns(IModelBackend backend, ToolRegistry tools, string root, AgentLoopOptions options, RunBudget? budget, IReadOnlyList<ChatMessage> opening)
{
    private readonly ToolContext _context = ToolContext.ForWorkspace(root);
    private IReadOnlyList<ChatMessage> _history = opening;

    public Usage Usage { get; private set; } = Usage.Zero;

    public UsdCost Cost { get; private set; } = UsdCost.Zero;

    public async Task<LoopOutcome> RunAsync(string? message, CancellationToken ct)
    {
        var history = message is null ? _history : [.. _history, ChatMessage.User(message)];
        long used = (long)Usage.PromptTokens + Usage.CompletionTokens;
        var left = budget is null ? null : new RunBudget(budget.MaxTokens is { } t ? Math.Max(0, t - used) : null, budget.MaxUsd is { } u ? Math.Max(0, u - Cost.Amount) : null);
        var result = await new AgentLoop(backend, tools, _context, options with { Budget = left }).RunAsync(history, ct).ConfigureAwait(false);
        _history = result.History;
        Usage += result.Usage;
        Cost += result.Cost;
        return result.Outcome;
    }
}

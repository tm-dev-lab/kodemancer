using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Agents.Guard;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Agents;

/// <summary>
/// The agent tool loop over <see cref="IModelBackend"/>, provider-agnostic. One instance runs one
/// session. Per step: shape the context (trim, compaction, summary), call the model, dispatch its
/// tool calls, then apply the stop rules, the near-limit warning and the reminder. The tool list is
/// fixed for the session and volatile text only goes at the end, so each request's prefix is the
/// previous request (LTP-030) except at the declared <see cref="LoopEvent.PrefixChanged"/> points.
/// </summary>
public sealed partial class AgentLoop
{
    /// <summary>LTP-010: final checks per session.</summary>
    public const int MaxFinalChecks = 2;

    /// <summary>LTP-021: reminder period in steps.</summary>
    public const int ReminderEvery = 25;

    /// <summary>LTP-021: reminder content cuts.</summary>
    public const int ReminderCriteriaBytes = 400;

    public const int ReminderFindingsBytes = 200;

    private readonly IModelBackend _backend;
    private readonly ToolContext _context;
    private readonly AgentLoopOptions _options;
    private readonly ToolRegistry _tools;
    private readonly EquatableList<ToolDefinition> _definitions;
    private readonly int _max;
    private readonly LoopGuard _guard;
    private readonly RereadCache? _reread;
    private readonly TokenEstimator _estimator = new();
    private readonly BudgetTracker _budget;
    private readonly SyntheticToolCallIdAllocator _ids = new("km");
    private readonly List<string> _touched = [];
    private List<ChatMessage> _history = [];
    private string? _cacheKey;
    private int _steps;
    private int _finalChecks;
    private int _commands;
    private bool _warned;
    private bool _started;

    public AgentLoop(IModelBackend backend, ToolRegistry registry, ToolContext context, AgentLoopOptions options)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Budget?.MaxUsd is not null && options.Pricer is null)
        {
            // A cost cap without a pricer could never trigger: a programming error, not a run outcome.
            throw new ArgumentException("Budget.MaxUsd requires a Pricer to measure cost.", nameof(options));
        }
        _backend = backend;
        _context = context;
        _options = options;
        // LTP-039 role view; with a spill store the loop sees whole results (LTP-050 cap) and cuts them itself.
        var view = registry.ForRole(options.Role);
        _tools = options.Spill is null ? view : view.WithResultCap(OutputCap.GenericCapBytes);
        // LTP-030: the tool list never changes during a session.
        _definitions = new EquatableList<ToolDefinition>(_tools.Definitions);
        _max = options.EffectiveMaxSteps;
        // M1-17 (Q6): Nants-only extras switch off one by one for the exit eval.
        _guard = new LoopGuard(options.Extras.Alternation, options.Extras.ExploreStreak);
        _reread = options.Extras.RereadCache ? new RereadCache() : null;
        _budget = new BudgetTracker(options.Budget, options.Pricer, options.MaxOutputTokens);
        _summaryThreshold = Math.Min((long)(options.ContextWindowTokens * 0.85), options.Context.SummaryMaxThresholdTokens);
    }

    /// <summary>
    /// Runs the session from <paramref name="opening"/>: the leading system messages and the briefing.
    /// Never throws for expected failures; every end is an <see cref="AgentLoopResult.Outcome"/>.
    /// The spill store, if any, is disposed when the session ends (LTP-033).
    /// </summary>
    public async Task<AgentLoopResult> RunAsync(IReadOnlyList<ChatMessage> opening, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(opening);
        if (_started)
        {
            throw new InvalidOperationException("An AgentLoop runs one session; create a new instance.");
        }
        _started = true;
        _history = opening.ToList();
        _cacheKey = _options.CacheKey
            ?? (_options.SessionId is { } session ? PromptCacheKey.For(_context.Sandbox.Root, session, _history) : null);
        try
        {
            var (outcome, text) = await LoopAsync(ct).ConfigureAwait(false);
            return new AgentLoopResult(outcome, text, _history.ToArray(), _steps, _budget.Usage, _budget.Cost, _commands);
        }
        finally
        {
            _options.Spill?.Dispose();
        }
    }

    private async Task<(LoopOutcome Outcome, string? Text)> LoopAsync(CancellationToken ct)
    {
        var dispatcher = new ToolDispatcher(_tools, _context, _guard, _reread, _options.Spill, Emit);
        while (true)
        {
            if (ct.IsCancellationRequested)
            {
                return (new LoopOutcome.Cancelled(), null);
            }
            if (_steps >= _max)
            {
                return await ExhaustedAsync(new ExhaustionReason.Steps(_max), ct).ConfigureAwait(false);
            }
            if (await PrepareContextAsync(ct).ConfigureAwait(false) is { } interrupted)
            {
                return (interrupted, null);
            }
            var call = await CallMainAsync(ct).ConfigureAwait(false);
            if (call.Stop is { } stop)
            {
                return (stop, null);
            }
            _steps++;
            ReleaseHeldReasoning();
            var message = call.Response!.Message;
            if (message.ToolCalls.Count == 0)
            {
                _history.Add(message);
                if (await FinalCheckAsync(message.Text, ct).ConfigureAwait(false))
                {
                    continue;
                }
                return (new LoopOutcome.Final(message.Text), message.Text);
            }
            var fixedIds = FixIds(message);
            if (fixedIds is null)
            {
                return (new LoopOutcome.ProtocolViolation("duplicate_tool_call_id"), null);
            }
            _history.Add(fixedIds);
            var dispatch = await dispatcher.RunAsync(fixedIds, _history, _steps, ct).ConfigureAwait(false);
            _history.AddRange(dispatch.Results);
            _commands += dispatch.CommandsRun;
            _touched.AddRange(dispatch.Paths);
            if (dispatch.Cancelled || ct.IsCancellationRequested)
            {
                return (new LoopOutcome.Cancelled(), null);
            }
            if (dispatch.HostSetup is { } setup)
            {
                // Decision Log Q2: the user performs the request; not an exhaustion, so no summary call.
                return (new LoopOutcome.HostSetupNeeded(setup), null);
            }
            if (dispatch.Stop is { } reason)
            {
                return await ExhaustedAsync(reason, ct).ConfigureAwait(false);
            }
            if (_options.Extras.LateStall && _guard.ShouldStall(_steps, _max))
            {
                return await ExhaustedAsync(new ExhaustionReason.Stalled(), ct).ConfigureAwait(false);
            }
            AfterToolStep();
        }
    }

    /// <summary>LTP-003 single near-limit warning, then the LTP-021 periodic reminder.</summary>
    private void AfterToolStep()
    {
        var remaining = _max - _steps;
        if (!_warned && remaining > 0 && remaining <= Math.Max(_max / 10, 3))
        {
            _warned = true;
            _history.Add(ChatMessage.User(LoopMessages.NearLimit(remaining, _options.Role == AgentRole.Developer)));
            Emit(new LoopEvent.NearLimitWarned(remaining));
        }
        if (_options.Extras.Reminder && _steps % ReminderEvery == 0 && remaining > 0)
        {
            AddReminder();
        }
    }

    /// <summary>LTP-021: Developer only, appended at the end, labeled as data.</summary>
    private void AddReminder()
    {
        if (ReminderText() is { } text)
        {
            _history.Add(ChatMessage.User(text));
            Emit(new LoopEvent.ReminderAdded(_steps));
        }
    }

    /// <summary>
    /// The reminder text for every caller (periodic, post-compaction, summary rebuild). The <c>reminder</c>
    /// extra is applied only at the periodic call site (LTP-021 a); (b) and the rebuild always keep it.
    /// </summary>
    private string? ReminderText()
    {
        if (_options.Role != AgentRole.Developer || _options.Reminder is not { } reminder)
        {
            return null;
        }
        var findings = reminder.OpenFindings is null ? null : OutputCap.Prefix(reminder.OpenFindings, ReminderFindingsBytes);
        return LoopMessages.Reminder(_max - _steps, OutputCap.Prefix(reminder.Criteria, ReminderCriteriaBytes), findings);
    }

    private bool LastIsReminder() =>
        _history.Count > 0 && _history[^1].Role == MessageRole.User && ReminderText() is not null
        && _history[^1].Text.StartsWith("[DATA: reminder", StringComparison.Ordinal);

    /// <summary>LTP-010: at most twice per session, only while steps remain, Developer only.</summary>
    private async Task<bool> FinalCheckAsync(string text, CancellationToken ct)
    {
        if (!_options.Extras.FinalCheck || _options.Role != AgentRole.Developer || _finalChecks >= MaxFinalChecks || _steps >= _max)
        {
            return false;
        }
        var gaps = await _options.FinalCheck.FindGapsAsync(new FinalCheckInput(text, _commands, _history.ToArray()), ct).ConfigureAwait(false);
        if (gaps.Count == 0)
        {
            return false;
        }
        _finalChecks++;
        _history.Add(ChatMessage.User(LoopMessages.BeforeFinishing(gaps)));
        Emit(new LoopEvent.FinalCheckGaps(gaps));
        return true;
    }

    /// <summary>
    /// LTP-009: empty ids get <c>km-synth-&lt;n&gt;</c> (monotonic, never colliding); a duplicate id in the
    /// response or against history fails the session before anything runs (null).
    /// </summary>
    private ChatMessage? FixIds(ChatMessage message)
    {
        var taken = _history.SelectMany(m => m.ToolCalls).Concat(message.ToolCalls)
            .Select(c => c.Id).Where(id => !ToolCallIds.IsMissing(id)).ToHashSet(StringComparer.Ordinal);
        var parts = new List<ContentPart>(message.Parts.Count);
        foreach (var part in message.Parts)
        {
            if (part is ToolCallPart call && ToolCallIds.IsMissing(call.Id))
            {
                var id = _ids.Next(taken);
                taken.Add(id);
                parts.Add(call with { Id = id });
            }
            else
            {
                parts.Add(part);
            }
        }
        var result = message with { Parts = parts };
        return ToolCallIds.CheckUnique(_history, result).IsSuccess ? result : null;
    }

    private void Emit(LoopEvent loopEvent) => _options.OnEvent?.Invoke(loopEvent);
}

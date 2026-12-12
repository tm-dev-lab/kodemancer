using System.Globalization;
using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tools;
using SecretRedactor = Kodemancer.Core.Permissions.SecretRedactor;
using Kodemancer.Hosting;

namespace Kodemancer.Cli;

/// <summary>
/// Turns what happens in a run into progress lines on stderr and session-log lines: model calls and usage, tool
/// calls and results, loop events, transport notices and permission events. Every text is redacted
/// (<see cref="SessionLog"/> and <see cref="SecretRedactor.ForEvent"/>).
/// </summary>
public sealed class RunObserver(TextWriter err, SessionLog log) : IPermissionEventSink
{
    private readonly Lock _gate = new();
    private int _step;

    public int Step => Volatile.Read(ref _step);

    public void Progress(string line)
    {
        lock (_gate)
        {
            err.WriteLine(SecretRedactor.Redact(line));
        }
    }

    public void ModelCall()
    {
        var step = Interlocked.Increment(ref _step);
        log.Write("model_call", ("step", step));
        Progress($"[step {step}] thinking...");
    }

    public void ModelResult(Result<ModelResponse, ProviderError> result)
    {
        if (!result.TryGetValue(out var response))
        {
            log.Write("provider_error", ("step", Step), ("error", result.Error.ToString()));
            Progress($"[step {Step}] provider error: {result.Error}");
            return;
        }
        var calls = response.Message.ToolCalls.Select(c => c.Name).ToList();
        var u = response.Usage ?? Usage.Zero;
        log.Write("model_response", ("step", Step), ("stop", response.StopReason.ToString()), ("tool_calls", calls),
            ("text", response.Message.Text));
        log.Write("usage", ("step", Step), ("prompt", u.PromptTokens), ("completion", u.CompletionTokens),
            ("cached", u.CachedTokens), ("reasoning", u.ReasoningTokens), ("cache_write", u.CacheWriteTokens));
    }

    public void ToolCall(string name, string argumentsJson)
    {
        log.Write("tool_call", ("step", Step), ("tool", name), ("args", SecretRedactor.ForEvent(argumentsJson)));
        Progress($"[step {Step}] {name} {Short(argumentsJson, 100)}");
    }

    public void ToolResult(string name, ToolOutput output)
    {
        log.Write("tool_result", ("step", Step), ("tool", name), ("error", output.IsError), ("denied", output.PermissionDenied),
            ("bytes", output.Content.Length), ("content", SecretRedactor.ForEvent(output.Content)));
        var status = output.PermissionDenied ? "denied" : output.IsError ? "error" : "ok";
        Progress($"           -> {status}: {Short(output.Content, 100)}");
    }

    public void Loop(LoopEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e is LoopEvent.ToolCalled or LoopEvent.ToolStarted)
        {
            return; // M3-22b: this observer logs each call itself (ObservedTool's tool_call and tool_result lines); M3-22j: a start says nothing new
        }
        log.Write("loop_event", ("event", e.GetType().Name), ("detail", e.ToString()));
        if (e is LoopEvent.NearLimitWarned or LoopEvent.Summarized or LoopEvent.SummaryFailed or LoopEvent.FinalCheckGaps)
        {
            Progress($"  note: {e}");
        }
    }

    /// <summary>Transport notices: retries, Throttle waits, pacing and Relaxed steps (PRV-016..PRV-025).</summary>
    public void Notice(TransportNotice n)
    {
        ArgumentNullException.ThrowIfNull(n);
        log.Write("notice", ("notice", n.GetType().Name), ("detail", n.ToString()));
        Progress(n switch
        {
            TransportNotice.Relaxed r => $"  notice: Relaxed (the provider refused `{r.Step}`; resent without it)",
            TransportNotice.ThrottleWait t => $"  notice: Throttle {t.Label}, waiting {t.RemainingSeconds}s (attempt {t.Attempt}/{t.Total})",
            TransportNotice.PaceWait p => $"  notice: pacing, waiting {p.Seconds}s",
            TransportNotice.Retry r => $"  notice: retry {r.Attempt}/{r.Total} ({r.ReasonCode})",
            _ => $"  notice: {n}",
        });
    }

    public void Publish(PermissionEvent permissionEvent)
    {
        ArgumentNullException.ThrowIfNull(permissionEvent);
        switch (permissionEvent)
        {
            case PermissionRequested r:
                log.Write("permission_requested", ("id", r.Request.RequestId), ("command", r.Request.Command));
                break;
            case PermissionResolved r:
                log.Write("permission_resolved", ("id", r.RequestId), ("applied", r.Applied.ToString()), ("persisted", r.Persisted), ("reason", r.Reason));
                break;
            case CommandAutoApproved a:
                log.Write("permission_auto_approved", ("code", a.Code), ("command", a.Command));
                Progress($"  auto-approved (full auto): {a.Command}");
                break;
            default:
                log.Write("permission_event", ("event", permissionEvent.GetType().Name), ("detail", permissionEvent.ToString()));
                if (permissionEvent is PermissionSettingsWarning w)
                {
                    Progress($"  warning: {w.Message}");
                }
                break;
        }
    }

    public void Outcome(AgentLoopResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        log.Write("outcome", ("stop", result.Outcome.StopCode), ("detail", result.Outcome.ToString()), ("steps", result.Steps),
            ("prompt", result.Usage.PromptTokens), ("completion", result.Usage.CompletionTokens),
            ("cost_usd", result.Cost.Amount), ("commands_run", result.CommandsRun), ("exit_code", ExitCodes.For(result.Outcome)));
        if (result.Outcome is LoopOutcome.BudgetExceeded b)
        {
            Progress($"  BudgetExceeded ({b.Kind}): the run stopped at its cap; raise --max-usd or continue by hand.");
        }
        Progress(string.Create(CultureInfo.InvariantCulture,
            $"stop: {result.Outcome.StopCode}, steps {result.Steps}, tokens {result.Usage.PromptTokens}+{result.Usage.CompletionTokens}, cost ${result.Cost.Amount:0.####}"));
    }

    private static string Short(string text, int max)
    {
        var one = string.Join(' ', (text ?? string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return one.Length <= max ? one : one[..max] + "...";
    }
}

/// <summary>Reports each model call and its result to the observer; behavior unchanged (PRV-001 decorator).</summary>
public sealed class ObservedBackend(IModelBackend inner, RunObserver observer) : IModelBackend
{
    public async Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        observer.ModelCall();
        var result = await inner.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        observer.ModelResult(result);
        return result;
    }
}

/// <summary>Reports a tool's calls and results; behavior unchanged.</summary>
public sealed class ObservedTool(ITool inner, RunObserver observer) : ITool
{
    public string Name => inner.Name;

    public ToolDefinition Definition => inner.Definition;

    public bool IsReadOnly => inner.IsReadOnly;

    public async Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        observer.ToolCall(Name, args.GetRawText());
        var output = await inner.ExecuteAsync(args, ctx, ct).ConfigureAwait(false);
        observer.ToolResult(Name, output);
        return output;
    }
}

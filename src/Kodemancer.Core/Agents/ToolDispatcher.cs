using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Agents.Guard;
using Kodemancer.Core.Agents.Spill;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Agents;

/// <summary>The tool results of one model response, ready to append, and why the session must end, if it must.</summary>
internal sealed record DispatchResult(
    IReadOnlyList<ChatMessage> Results, ExhaustionReason? Stop, bool Cancelled, int CommandsRun, IReadOnlyList<string> Paths)
{
    /// <summary>A valid <c>request_host_setup</c> call: the run ends with it (Decision Log Q2).</summary>
    public HostSetupRequest? HostSetup { get; init; }
}

/// <summary>
/// Runs the calls of one assistant message in order (LTP-007): exactly one result per call, same id,
/// same order. Tool failures are data (LTP-008, done by <see cref="ToolRegistry"/>). Stop is checked
/// between calls and after each one (LTP-006); once a stop fires, the remaining calls get the fixed
/// "not executed" result. The batch is budgeted together and cut with spill (LTP-031..LTP-033),
/// then detector notes ride at the end of each result (LTP-020).
/// </summary>
internal sealed class ToolDispatcher(
    ToolRegistry registry, ToolContext context, LoopGuard guard, RereadCache? reread, IOutputSpillStore? spill, Action<LoopEvent> emit)
{
    public async Task<DispatchResult> RunAsync(ChatMessage message, IReadOnlyList<ChatMessage> history, int step, CancellationToken ct)
    {
        var calls = message.ToolCalls;
        var outputs = new (string Content, bool IsError, IReadOnlyList<string> Notes)[calls.Count];
        ExhaustionReason? stop = null;
        var cancelled = false;
        var commands = 0;
        var paths = new List<string>();
        HostSetupRequest? hostSetup = null;
        for (var i = 0; i < calls.Count; i++)
        {
            var call = calls[i];
            if (stop is not null || hostSetup is not null || cancelled || ct.IsCancellationRequested)
            {
                cancelled |= ct.IsCancellationRequested;
                outputs[i] = (LoopMessages.NotExecuted, true, []);
                continue;
            }
            ToolOutput output;
            emit(new LoopEvent.ToolStarted(call.Id, call.Name, call.Name == "run_command" ? CommandArg(call.ArgumentsJson) : null)); // M3-22j
            var started = Stopwatch.GetTimestamp();
            try
            {
                output = await registry.ExecuteAsync(call.Name, call.ArgumentsJson, context, ct).ConfigureAwait(false);
                emit(Called(call, output, Stopwatch.GetElapsedTime(started)));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                cancelled = true;
                outputs[i] = (LoopMessages.NotExecuted, true, []);
                continue;
            }
            paths.AddRange(PathArgs(call.ArgumentsJson));
            if (call.Name == "run_command" && !output.IsError)
            {
                commands++;
            }
            if (ct.IsCancellationRequested)
            {
                // LTP-006: a Stop that released an approval ends the session before the denial is counted.
                cancelled = true;
                outputs[i] = (output.Content, output.IsError, []);
                continue;
            }
            var verdict = guard.Observe(call.Name, call.ArgumentsJson, output.Content, output.PermissionDenied, step);
            foreach (var kind in verdict.NoteKinds)
            {
                emit(new LoopEvent.GuardNote(call.Id, kind));
            }
            var content = reread?.Observe(call, output.Content, output.IsError, history) ?? output.Content;
            outputs[i] = (content, output.IsError, verdict.Notes);
            stop ??= verdict.Stop;
            hostSetup ??= output.HostSetup;
        }
        var results = Budget(calls, outputs);
        return new DispatchResult(results, stop, cancelled, commands, paths) { HostSetup = hostSetup };
    }

    /// <summary>M3-22b: the session log's view of one call, redacted before it is cut (<see cref="LogTail"/>).</summary>
    private static LoopEvent.ToolCalled Called(ToolCallPart call, ToolOutput output, TimeSpan elapsed)
    {
        var outcome = output.PermissionDenied ? LoopEvent.ToolCalled.Denied : output.IsError ? LoopEvent.ToolCalled.Failed : LoopEvent.ToolCalled.Ok;
        var reason = outcome == LoopEvent.ToolCalled.Ok ? null : LogTail.Summary(output.Content.Split('\n', 2)[0]);
        var tail = call.Name == "run_command" ? LogTail.Of(output.Content) : null;
        return new LoopEvent.ToolCalled(call.Id, call.Name, LogTail.Summary(call.ArgumentsJson), outcome, reason,
            (long)elapsed.TotalMilliseconds, output.Command, tail) { ReasonCode = output.DenialCode };
    }

    /// <summary>LTP-031/LTP-032: allocate the response budget, cut with head and tail, store the full text when possible.</summary>
    private List<ChatMessage> Budget(IReadOnlyList<ToolCallPart> calls, (string Content, bool IsError, IReadOnlyList<string> Notes)[] outputs)
    {
        var lengths = outputs.Select(o => Encoding.UTF8.GetByteCount(o.Content)).ToArray();
        var shares = ResponseBudget.Allocate(lengths);
        var results = new List<ChatMessage>(calls.Count);
        for (var i = 0; i < calls.Count; i++)
        {
            var (content, isError, notes) = outputs[i];
            if (lengths[i] > shares[i])
            {
                var stored = spill?.Store(content);
                content = OutputCap.HeadTail(content, shares[i], stored);
                emit(new LoopEvent.Spilled(calls[i].Id, lengths[i], shares[i], stored));
            }
            if (notes.Count > 0)
            {
                // LTP-020: notes at the end of the result, after a blank line; never separate messages.
                content += "\n\n" + string.Join("\n\n", notes);
            }
            results.Add(ChatMessage.ToolResult(calls[i].Id, content, isError));
        }
        return results;
    }

    /// <summary>M3-22j: the <c>command</c> argument of a <c>run_command</c> call, redacted; null when it is missing or not text.</summary>
    private static string? CommandArg(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("command", out var c)
                && c.ValueKind == JsonValueKind.String ? LogTail.Redacted(c.GetString()) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null; // bad arguments are reported to the model by the registry (LTP-008)
        }
    }

    /// <summary>String <c>path</c> arguments of a call (LTP-037 touched files).</summary>
    private static IEnumerable<string> PathArgs(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String
                && p.GetString() is { Length: > 0 } path)
            {
                return [path];
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // Bad arguments were already reported to the model by the registry (LTP-008).
        }
        return [];
    }
}

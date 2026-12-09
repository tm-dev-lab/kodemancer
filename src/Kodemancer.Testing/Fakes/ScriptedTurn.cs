using Kodemancer.Core.Models;

namespace Kodemancer.Testing.Fakes;

/// <summary>
/// A tool call in a script. A null id stays missing in the turn; <see cref="FakeModelBackend"/> gives it a
/// synthetic one (<c>fake-call-&lt;n&gt;</c>) when it plays the turn (LTP-009).
/// </summary>
public sealed record FakeToolCall(string? Id, string Name, string ArgumentsJson);

/// <summary>One scripted model turn: a response, a provider error, or a streamed response.</summary>
public abstract record ScriptedTurn
{
    private protected ScriptedTurn()
    {
    }

    /// <summary>A complete response returned in one piece.</summary>
    public sealed record Respond(ModelResponse Response) : ScriptedTurn;

    /// <summary>The backend fails this turn with a provider error.</summary>
    public sealed record Fail(ProviderError Error) : ScriptedTurn;

    /// <summary>
    /// Deltas streamed before the final response. <see cref="FakeModelBackend.CompleteAsync"/>
    /// returns the same final response (PRV-001).
    /// </summary>
    public sealed record Streamed(EquatableList<StreamEvent> Deltas, ModelResponse Response) : ScriptedTurn;

    public static ScriptedTurn FromText(string text, Usage? usage = null) =>
        new Respond(BuildResponse(text, [], usage));

    public static ScriptedTurn FromToolCalls(IEnumerable<FakeToolCall> calls, Usage? usage = null) =>
        new Respond(BuildResponse(null, calls, usage));

    public static ScriptedTurn FromTextAndToolCalls(string text, IEnumerable<FakeToolCall> calls, Usage? usage = null) =>
        new Respond(BuildResponse(text, calls, usage));

    public static ScriptedTurn FromError(ProviderError error) => new Fail(error);

    /// <summary>Streams each chunk as a text delta, then usage, then the joined text as the final response.</summary>
    public static ScriptedTurn FromTextChunks(IEnumerable<string> chunks, Usage? usage = null)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        var list = chunks.ToArray();
        var response = BuildResponse(string.Concat(list), [], usage);
        var deltas = list.Select(c => (StreamEvent)new StreamEvent.TextDelta(c))
            .Append(new StreamEvent.UsageReported(response.Usage ?? FakeScript.DefaultUsage))
            .ToArray();
        return new Streamed(deltas, response);
    }

    /// <summary>
    /// Builds a response. Calls without an id keep an empty id; the backend fills it when it plays
    /// the turn, so ids stay unique per backend whatever mix of turns is played (LTP-009).
    /// </summary>
    internal static ModelResponse BuildResponse(string? text, IEnumerable<FakeToolCall> calls, Usage? usage)
    {
        ArgumentNullException.ThrowIfNull(calls);
        var parts = new List<ContentPart>();
        if (!string.IsNullOrEmpty(text))
        {
            parts.Add(new TextPart(text));
        }
        foreach (var call in calls)
        {
            var id = ToolCallIds.IsMissing(call.Id) ? "" : call.Id!;
            parts.Add(new ToolCallPart(id, call.Name, call.ArgumentsJson));
        }
        var hasCalls = parts.OfType<ToolCallPart>().Any();
        return new ModelResponse(
            new ChatMessage(MessageRole.Assistant, parts),
            hasCalls ? StopReason.ToolCalls : StopReason.EndTurn,
            usage ?? FakeScript.DefaultUsage);
    }
}

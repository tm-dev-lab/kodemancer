using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.ChatCompletions;

/// <summary>
/// Accumulates one Chat Completions SSE stream (PRV-030). Each <c>data:</c> payload goes to
/// <see cref="Feed"/>, which returns the deltas to emit and, for an <c>error</c> chunk, the error.
/// Tool calls are assembled by <c>index</c>; chunks without one (one complete call per chunk) are keyed by
/// <c>id</c>, and a <c>function.name</c> resent whole in every chunk (older Ollama/vLLM) is kept once.
/// Not thread-safe; one per attempt.
/// </summary>
public sealed class ChatStreamAccumulator
{
    private readonly StringBuilder _text = new();
    private readonly SortedDictionary<int, ToolCallBuilder> _calls = [];
    private string? _finish;

    /// <summary>True once <c>[DONE]</c> arrived.</summary>
    public bool Done { get; private set; }

    /// <summary>PRV-030: complete with <c>[DONE]</c> or a <c>finish_reason</c>; otherwise the stream is <c>no_final</c>.</summary>
    public bool Complete => Done || _finish is not null;

    /// <summary>True once a choice carried a <c>finish_reason</c>.</summary>
    public bool Finished => _finish is not null;

    public Usage? Usage { get; private set; }

    /// <summary>Takes one data payload; appends deltas to <paramref name="deltas"/>. Returns the error of an error chunk.</summary>
    public ProviderError? Feed(string data, List<StreamEvent> deltas)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(deltas);
        if (data.Trim() == "[DONE]")
        {
            Done = true;
            return null;
        }
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            return null; // PRV-030: unparseable data lines are ignored.
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            if (ChatResponseReader.BodyError(root) is { } error)
            {
                return error; // PRV-012, PRV-030.
            }
            if (root.TryGetProperty("usage", out var usage) && ChatResponseReader.ParseUsage(usage) is { } parsed)
            {
                Usage = parsed;
                deltas.Add(new StreamEvent.UsageReported(parsed));
            }
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                FeedChoice(choices[0], deltas);
            }
            return null;
        }
    }

    /// <summary>The response, built exactly as the non-streaming parser builds it (PRV-001).</summary>
    public Result<ModelResponse, ProviderError> Build() =>
        ChatResponseReader.Assemble(_text.ToString(), _calls.Values.Select(c => c.Build()).ToArray(), _finish, Usage);

    private void FeedChoice(JsonElement choice, List<StreamEvent> deltas)
    {
        if (ChatResponseReader.Text(choice, "finish_reason") is { } finish)
        {
            _finish = finish;
        }
        if (!choice.TryGetProperty("delta", out var delta) || delta.ValueKind != JsonValueKind.Object)
        {
            return;
        }
        // PRV-030 (Open question 7): DeepSeek/Qwen send reasoning_content, others reasoning.
        var reasoning = ChatResponseReader.Text(delta, "reasoning_content") ?? ChatResponseReader.Text(delta, "reasoning");
        if (!string.IsNullOrEmpty(reasoning))
        {
            deltas.Add(new StreamEvent.ReasoningDelta(reasoning));
        }
        var content = ChatResponseReader.Text(delta, "content");
        if (!string.IsNullOrEmpty(content))
        {
            _text.Append(content);
            deltas.Add(new StreamEvent.TextDelta(content)); // PRV-055: empty deltas are not emitted.
        }
        if (delta.TryGetProperty("tool_calls", out var calls) && calls.ValueKind == JsonValueKind.Array)
        {
            var position = 0;
            foreach (var call in calls.EnumerateArray())
            {
                FeedToolCall(call, position++, deltas);
            }
        }
    }

    // PRV-030: by index; set id when present, concatenate name and arguments, serialize non-string arguments.
    private void FeedToolCall(JsonElement call, int position, List<StreamEvent> deltas)
    {
        if (call.ValueKind != JsonValueKind.Object)
        {
            return;
        }
        var id = ChatResponseReader.Text(call, "id");
        var index = call.TryGetProperty("index", out var i) && i.TryGetInt32(out var parsed) ? parsed : IndexWithout(id, position);
        if (!_calls.TryGetValue(index, out var builder))
        {
            builder = new ToolCallBuilder();
            _calls[index] = builder;
        }
        if (!string.IsNullOrEmpty(id))
        {
            builder.Id = id;
        }
        string? name = null;
        var fragment = string.Empty;
        if (call.TryGetProperty("function", out var function) && function.ValueKind == JsonValueKind.Object)
        {
            name = ChatResponseReader.Text(function, "name");
            if (!string.IsNullOrEmpty(name) && builder.Name.Length > 0 && builder.Name.Equals(name))
            {
                name = null; // the whole name again, not a fragment
            }
            builder.Name.Append(name);
            if (function.TryGetProperty("arguments", out var args))
            {
                fragment = ChatResponseReader.ArgumentsText(args);
                builder.Arguments.Append(fragment);
            }
        }
        deltas.Add(new StreamEvent.ToolCallDelta(index, string.IsNullOrEmpty(id) ? null : id, string.IsNullOrEmpty(name) ? null : name, fragment));
    }

    // No index: a known id continues its call, a new id opens the next slot, no id continues the last call
    // (or takes the chunk position when there is none yet).
    private int IndexWithout(string? id, int position)
    {
        if (!string.IsNullOrEmpty(id))
        {
            foreach (var (key, existing) in _calls)
            {
                if (existing.Id == id)
                {
                    return key;
                }
            }
            return _calls.Count == 0 ? position : _calls.Keys.Max() + 1 + position;
        }
        return _calls.Count == 0 ? position : _calls.Keys.Max();
    }

    private sealed class ToolCallBuilder
    {
        public string Id { get; set; } = string.Empty;

        public StringBuilder Name { get; } = new();

        public StringBuilder Arguments { get; } = new();

        public ToolCallPart Build() => new(Id, Name.ToString(), Arguments.ToString());
    }
}

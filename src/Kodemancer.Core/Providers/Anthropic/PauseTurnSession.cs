using Kodemancer.Core.Models;

namespace Kodemancer.Core.Providers.Anthropic;

/// <summary>
/// PRV-043: <c>pause_turn</c> continuation. The server loop hit its limit; the same request is resent with
/// the content received so far appended as the final assistant message (the wire merges it into a
/// preceding assistant message; no user message is added). Up to <see cref="MaxContinuations"/>
/// continuations per call. The web search's <c>max_uses</c> for a continuation is what remains; when
/// nothing remains the tool is dropped (not a rejection). The final response joins the blocks in order
/// and sums usage and search counts. Past the cap, a turn with text or calls finishes as end turn; one
/// without is <c>incomplete(pause_turn)</c>. One per call; not thread-safe.
/// </summary>
internal sealed class PauseTurnSession(ModelRequest original)
{
    private readonly ModelRequest _original = original;

    public const int MaxContinuations = 5;

    private readonly List<string> _blocks = [];
    private Usage? _usage;
    private int _searches;
    private int _continuations;

    /// <summary>The request to send now: the original, or a continuation.</summary>
    public ModelRequest Request { get; private set; } = original;

    /// <summary>Takes a successful reply; true when it paused and another continuation is allowed.</summary>
    public bool Continue(AnthropicTurn turn)
    {
        ArgumentNullException.ThrowIfNull(turn);
        if (!turn.Paused || _continuations >= MaxContinuations)
        {
            return false;
        }
        Add(turn);
        _continuations++;
        var sofar = AnthropicResponseReader.FromBlocks(_blocks, "pause_turn", null, 0, responseJson: false).Result;
        var request = _original with { Messages = [.. _original.Messages, sofar.Value.Message] };
        if (_original.WebSearchMaxUses is { } max)
        {
            var remaining = max - _searches;
            request = remaining > 0 ? request with { WebSearchMaxUses = remaining } : request with { WebSearch = false, WebSearchMaxUses = null };
        }
        Request = request;
        return true;
    }

    /// <summary>The call's response: the last reply alone, or every continuation joined (PRV-043).</summary>
    public Result<ModelResponse, ProviderError> Finish(AnthropicTurn last)
    {
        ArgumentNullException.ThrowIfNull(last);
        if (_continuations == 0 && !last.Paused)
        {
            return last.Result;
        }
        Add(last);
        var stop = last.Paused ? null : last.StopReason; // Past the cap a paused turn with output is end turn.
        var joined = AnthropicResponseReader.FromBlocks(_blocks, stop, _usage, _searches, _original.ResponseJson).Result;
        if (!joined.IsSuccess && last.Paused)
        {
            return new ProviderError.BadResponse(BadResponseKind.Incomplete, ProviderCode.TryCreate("pause_turn"));
        }
        return joined;
    }

    private void Add(AnthropicTurn turn)
    {
        _blocks.AddRange(turn.Blocks);
        if (turn.Result.TryGetValue(out var response))
        {
            if (response.Usage is { } usage)
            {
                _usage = _usage is null ? usage : _usage + usage;
            }
            _searches += response.WebSearchCalls;
        }
    }
}

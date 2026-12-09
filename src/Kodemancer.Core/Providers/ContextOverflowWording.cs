using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Providers;

/// <summary>
/// PRV-027, LTP-038: recognizes a provider's context-overflow wording and rewrites the error to carry
/// the <c>context_length_exceeded</c> code the loop understands (<c>Agents.Context.ContextOverflow</c>),
/// since errors never carry free text (PRV-007). Only the structured code/type and <c>error.message</c>
/// are read (PRV-073), never the rest of the body. Shared by every adapter.
/// </summary>
public static class ContextOverflowWording
{
    /// <summary>The code the loop recognizes; equal to <c>ContextOverflow.Code</c> (a test pins it).</summary>
    public const string Code = "context_length_exceeded";

    /// <summary>PRV-027 phrase list (case-insensitive substrings of <c>error.message</c>).</summary>
    public static IReadOnlyList<string> Phrases { get; } =
    [
        "context length", "maximum context", "context window", "prompt is too long", "prompt too long",
        "input is too long", "too many tokens", "exceeds the available context", "range of input length",
        "context limit", "exceeds the maximum number of tokens",
    ];

    private static readonly ProviderCode OverflowCode = ProviderCode.TryCreate(Code)
        ?? throw new InvalidOperationException("The overflow code must pass the sanitizer.");

    /// <summary>True when the error fields name a context overflow by code, type or message wording.</summary>
    public static bool Matches(ErrorFields? fields)
    {
        if (fields is null)
        {
            return false;
        }
        if (string.Equals(fields.Code, Code, StringComparison.OrdinalIgnoreCase)
            || string.Equals(fields.Type, Code, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        var message = fields.Message;
        return message is not null && Phrases.Any(p => message.Contains(p, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// PRV-027: a 400/422 whose fields name an overflow becomes <c>HttpStatus(status, context_length_exceeded)</c>.
    /// Other statuses (413 is already an overflow) and limits are returned unchanged.
    /// </summary>
    public static ProviderError ForHttp(ProviderError error, ErrorFields? fields) =>
        error is ProviderError.HttpStatus { StatusCode: 400 or 422 } http && Matches(fields)
            ? http with { Code = OverflowCode }
            : error;

    /// <summary>
    /// PRV-027: an error object in a 200 body or a stream error event that names an overflow becomes
    /// <c>BadResponse(provider_error, context_length_exceeded)</c>. Limits and throttles are unchanged.
    /// </summary>
    public static ProviderError ForBody(ProviderError error, ErrorFields? fields) =>
        error is ProviderError.BadResponse { Kind: BadResponseKind.ProviderError } bad && Matches(fields)
            ? bad with { Code = OverflowCode }
            : error;

    /// <summary>
    /// True when <paramref name="error"/> is an overflow as the loop sees it (413, or the code on a
    /// 400/422 or a bad response). Adapters surface these at once: overflow is never retried or relaxed.
    /// </summary>
    public static bool IsOverflow(ProviderError error) => error switch
    {
        ProviderError.HttpStatus { StatusCode: 413 } => true,
        ProviderError.HttpStatus { StatusCode: 400 or 422, Code.Value: Code } => true,
        ProviderError.BadResponse { Code.Value: Code } => true,
        _ => false,
    };
}

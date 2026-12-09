using System.Text.Json;

namespace Kodemancer.Core.Providers.Transport;

/// <summary>
/// The structured fields of a provider error object, read only from JSON (PRV-073): free body
/// text outside <c>error.message</c> is never looked at. All values are raw and unsanitized: use
/// them for classification, never for display (PRV-007).
/// </summary>
public sealed record ErrorFields(string? Type, string? Code, string? Message, string? Status)
{
    /// <summary>Gemini <c>details[].violations[].quotaId</c> values (PRV-023).</summary>
    public IReadOnlyList<string> QuotaIds { get; init; } = [];

    /// <summary>Gemini <c>retry_delay</c>/<c>retryDelay</c> or <c>details[].retryDelay</c> text (PRV-024).</summary>
    public string? RetryDelay { get; init; }

    /// <summary>The fields that may become a sanitized provider code, most specific first (PRV-008).</summary>
    public IEnumerable<string?> CodeCandidates => [Code, Type, Status];

    /// <summary>True when the code or type equals one of <paramref name="codes"/>, case-insensitively.</summary>
    public bool HasCode(IReadOnlySet<string> codes) =>
        (Code is not null && codes.Contains(Code)) || (Type is not null && codes.Contains(Type));

    /// <summary>
    /// Parses a response body and returns the error object's fields, or null when the body has no
    /// error. Handles <c>{"error":{...}}</c>, Anthropic <c>{"type":"error","error":{...}}</c>,
    /// Gemini (numeric <c>code</c>, <c>status</c>, <c>details</c>) and <c>{"error":"text"}</c>.
    /// </summary>
    public static ErrorFields? FromBody(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty)
        {
            return null;
        }
        try
        {
            using var doc = JsonDocument.Parse(body.ToArray());
            return FromRoot(doc.RootElement);
        }
        catch (JsonException)
        {
            // Not JSON: there are no structured fields to classify by (PRV-073).
            return null;
        }
    }

    /// <summary>Reads the error object of an already parsed body or event (see <see cref="FromBody"/>).</summary>
    public static ErrorFields? FromRoot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (root.TryGetProperty("error", out var error))
        {
            return error.ValueKind switch
            {
                JsonValueKind.Object => FromErrorObject(error),
                JsonValueKind.String => new ErrorFields(null, null, error.GetString(), null),
                _ => null,
            };
        }
        // Anthropic error without a nested object: {"type":"error", ...}.
        return Text(root, "type") == "error" ? new ErrorFields("error", null, Text(root, "message"), null) : null;
    }

    /// <summary>Reads the fields of an error object itself (for example a stream <c>error</c> event's payload).</summary>
    public static ErrorFields FromErrorObject(JsonElement error)
    {
        var details = error.TryGetProperty("details", out var d) && d.ValueKind == JsonValueKind.Array ? d : default;
        var quotaIds = new List<string>();
        string? detailDelay = null;
        if (details.ValueKind == JsonValueKind.Array)
        {
            foreach (var detail in details.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
            {
                detailDelay ??= Text(detail, "retryDelay");
                if (detail.TryGetProperty("violations", out var violations) && violations.ValueKind == JsonValueKind.Array)
                {
                    quotaIds.AddRange(violations.EnumerateArray().Select(v => Text(v, "quotaId")).OfType<string>());
                }
            }
        }
        return new ErrorFields(Text(error, "type"), Text(error, "code"), Text(error, "message"), Text(error, "status"))
        {
            QuotaIds = quotaIds,
            RetryDelay = Text(error, "retry_delay") ?? Text(error, "retryDelay") ?? detailDelay,
        };
    }

    // Strings as is; numbers as text (PRV-008 accepts numeric codes); anything else is absent.
    private static string? Text(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var value))
        {
            return null;
        }
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
    }
}

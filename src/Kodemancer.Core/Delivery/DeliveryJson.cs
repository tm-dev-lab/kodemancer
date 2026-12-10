using System.Text.Json;
using System.Text.Json.Serialization;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>
/// JSON shape of delivery state, receipts and spend: snake_case names, enums as stable upper-case strings
/// (<c>IN_REVIEW</c>, never ordinals), so the files stay readable and a renamed member never shifts meaning.
/// </summary>
public static class DeliveryJson
{
    public static readonly JsonSerializerOptions Options = Create(indented: true);

    /// <summary>One line per record, for JSONL files.</summary>
    public static readonly JsonSerializerOptions Line = Create(indented: false);

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);

    /// <summary>Malformed JSON, a missing required field or an unknown enum value is <c>invalid_state</c>.</summary>
    public static Result<T, DeliveryError> Deserialize<T>(ReadOnlySpan<byte> json)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options) is { } value
                ? value
                : new DeliveryError(DeliveryCodes.InvalidState, "the file holds JSON null");
        }
        catch (JsonException ex)
        {
            return new DeliveryError(DeliveryCodes.InvalidState, ex.Message);
        }
    }

    private static JsonSerializerOptions Create(bool indented) => new()
    {
        WriteIndented = indented,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseUpper, allowIntegerValues: false) },
    };
}

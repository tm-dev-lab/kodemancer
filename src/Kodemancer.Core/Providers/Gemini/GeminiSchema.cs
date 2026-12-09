using System.Text.Json;

namespace Kodemancer.Core.Providers.Gemini;

/// <summary>
/// Tool parameter schemas as Gemini takes them (PRV-047 tools are flat <c>{type:"function", name,
/// description, parameters}</c>). The rulebook names no schema rewrite, so the sanitizing is deliberately
/// small (Decision Log, M1-11): meta keywords that carry no constraint and that Gemini's schema subset
/// refuses (<c>$schema</c>, <c>$id</c>, <c>$comment</c>) are removed at every schema position (never inside
/// <c>properties</c> names, <c>enum</c> or <c>const</c> values, which are data), and a tool without
/// parameters (a non-object schema, or an object schema without properties) sends no <c>parameters</c>,
/// since Gemini refuses an object type with empty properties. Everything else is passed unchanged.
/// </summary>
internal static class GeminiSchema
{
    /// <summary>Keywords removed wherever a schema stands.</summary>
    public static IReadOnlySet<string> DroppedKeywords { get; } = new HashSet<string>(["$schema", "$id", "$comment"], StringComparer.Ordinal);

    private static readonly HashSet<string> SchemaMaps = new(["properties", "patternProperties", "$defs", "definitions", "dependentSchemas"], StringComparer.Ordinal);

    private static readonly HashSet<string> SchemaLists = new(["anyOf", "oneOf", "allOf", "prefixItems"], StringComparer.Ordinal);

    private static readonly HashSet<string> SchemaValues = new(
        ["items", "not", "additionalProperties", "contains", "propertyNames", "if", "then", "else", "unevaluatedItems", "unevaluatedProperties"],
        StringComparer.Ordinal);

    /// <summary>True when the tool has parameters worth declaring.</summary>
    public static bool HasParameters(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return false;
        }
        var hasProperties = schema.TryGetProperty("properties", out var properties)
            && properties.ValueKind == JsonValueKind.Object && properties.EnumerateObject().Any();
        return hasProperties || !IsObjectType(schema);
    }

    /// <summary>Writes <paramref name="schema"/> without the dropped keywords.</summary>
    public static void Write(Utf8JsonWriter json, JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            schema.WriteTo(json); // true/false schemas and anything else stay as they are.
            return;
        }
        json.WriteStartObject();
        foreach (var keyword in schema.EnumerateObject())
        {
            if (DroppedKeywords.Contains(keyword.Name))
            {
                continue;
            }
            json.WritePropertyName(keyword.Name);
            if (SchemaMaps.Contains(keyword.Name) && keyword.Value.ValueKind == JsonValueKind.Object)
            {
                json.WriteStartObject();
                foreach (var entry in keyword.Value.EnumerateObject())
                {
                    json.WritePropertyName(entry.Name);
                    Write(json, entry.Value);
                }
                json.WriteEndObject();
            }
            else if ((SchemaLists.Contains(keyword.Name) || keyword.Name == "items") && keyword.Value.ValueKind == JsonValueKind.Array)
            {
                json.WriteStartArray();
                foreach (var entry in keyword.Value.EnumerateArray())
                {
                    Write(json, entry);
                }
                json.WriteEndArray();
            }
            else if (SchemaValues.Contains(keyword.Name))
            {
                Write(json, keyword.Value);
            }
            else
            {
                keyword.Value.WriteTo(json);
            }
        }
        json.WriteEndObject();
    }

    // An absent type counts as object (the usual tool schema).
    private static bool IsObjectType(JsonElement schema) =>
        !schema.TryGetProperty("type", out var type) || (type.ValueKind == JsonValueKind.String && type.GetString() == "object");
}

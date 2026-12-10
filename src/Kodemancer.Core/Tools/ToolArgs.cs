using System.Globalization;
using System.Text.Json;

namespace Kodemancer.Core.Tools;

/// <summary>Argument readers whose failures are model-facing messages (LTP-008, LTP-044).</summary>
public static class ToolArgs
{
    /// <summary>Reads a string field; null with <paramref name="error"/> set when required and missing.</summary>
    public static string? Text(JsonElement args, string key, bool required, out string? error)
    {
        error = null;
        if (args.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
        {
            if (!TryGetString(v, out var text))
            {
                error = InvalidText(key);
            }
            return text;
        }
        if (required || (args.TryGetProperty(key, out v) && v.ValueKind != JsonValueKind.Null))
        {
            error = $"field `{key}` (string) is required";
        }
        return null;
    }

    /// <summary>Optional integer ≥ 1; numeric strings accepted (LTP-044).</summary>
    public static int? PositiveInt(JsonElement args, string key, out string? error)
    {
        error = null;
        if (!args.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        int value = 0;
        bool ok;
        if (v.ValueKind == JsonValueKind.Number)
        {
            ok = v.TryGetInt32(out value);
        }
        else if (v.ValueKind == JsonValueKind.String)
        {
            if (!TryGetString(v, out var text))
            {
                error = InvalidText(key);
                return null;
            }
            ok = int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }
        else
        {
            ok = false;
        }
        if (!ok || value < 1)
        {
            error = $"`{key}` must be an integer >= 1";
            return null;
        }
        return value;
    }

    public static bool Bool(JsonElement args, string key, bool fallback, out string? error)
    {
        error = null;
        if (!args.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return fallback;
        }
        if (v.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return v.GetBoolean();
        }
        error = $"`{key}` must be a boolean";
        return fallback;
    }

    /// <summary>
    /// A lone surrogate escape such as <c>"\ud83d"</c> parses as JSON but makes
    /// <see cref="JsonElement.GetString"/> throw; it becomes a field error instead (LTP-008).
    /// </summary>
    internal static bool TryGetString(JsonElement v, out string? text)
    {
        try
        {
            text = v.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            text = null;
            return false;
        }
    }

    private static string InvalidText(string key) => $"field `{key}` is not valid text (invalid UTF-16 escape)";

    /// <summary>Parses a JSON-Schema literal for a <see cref="Models.ToolDefinition"/>.</summary>
    public static JsonElement Schema(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

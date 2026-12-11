using System.Text;
using System.Text.Json;

namespace Kodemancer.Core.Agents.Guard;

/// <summary>Detection kind of a tool (LTP-013). Every new tool must be classified here.</summary>
public enum ToolKind
{
    Explore,
    Edit,
    Act,
    Other,
}

/// <summary>LTP-013 classification by tool name, with Kodemancer's names (<c>search</c>, <c>str_replace</c>).</summary>
public static class ToolKinds
{
    public static ToolKind Of(string toolName) => toolName switch
    {
        "read_file" or "list_dir" or "search" or "search_code" or "diff_file" or "view_screenshot" => ToolKind.Explore,
        "write_file" or "apply_patch" or "str_replace" or "generate_image" => ToolKind.Edit,
        "run_command" or "run_browser_tests" or "write_plan" or "write_profile" or "write_fix" => ToolKind.Act,
        _ => ToolKind.Other,
    };
}

/// <summary>
/// LTP-012 call signatures: <c>(name, canonical arguments)</c>, where canonical arguments are the
/// JSON with object keys sorted at every level; text that is not JSON is compared raw. The full
/// signature adds the exact result text.
/// </summary>
public static class CallSignature
{
    public static string Args(string name, string argumentsJson) => name + "\u0000" + Canonical(argumentsJson);

    public static string Full(string name, string argumentsJson, string result) => Args(name, argumentsJson) + "\u0000" + result;

    /// <summary>Canonical JSON (sorted keys, no whitespace); the raw text when it is not JSON.</summary>
    public static string Canonical(string argumentsJson)
    {
        ArgumentNullException.ThrowIfNull(argumentsJson);
        var text = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var sb = new StringBuilder();
            Write(doc.RootElement, sb);
            return sb.ToString();
        }
        catch (JsonException)
        {
            return argumentsJson;
        }
    }

    private static void Write(JsonElement e, StringBuilder sb)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                sb.Append('{');
                var first = true;
                foreach (var p in e.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        sb.Append(',');
                    }
                    first = false;
                    sb.Append(JsonSerializer.Serialize(p.Name)).Append(':');
                    Write(p.Value, sb);
                }
                sb.Append('}');
                break;
            case JsonValueKind.Array:
                sb.Append('[');
                var firstItem = true;
                foreach (var item in e.EnumerateArray())
                {
                    if (!firstItem)
                    {
                        sb.Append(',');
                    }
                    firstItem = false;
                    Write(item, sb);
                }
                sb.Append(']');
                break;
            default:
                // Scalars: the raw token keeps numbers exact; strings are re-escaped canonically.
                sb.Append(e.ValueKind == JsonValueKind.String ? JsonSerializer.Serialize(SafeString(e)) : e.GetRawText());
                break;
        }
    }

    private static string SafeString(JsonElement e)
    {
        try
        {
            return e.GetString() ?? "";
        }
        catch (InvalidOperationException)
        {
            return e.GetRawText(); // a lone surrogate escape: compare the raw token
        }
    }
}

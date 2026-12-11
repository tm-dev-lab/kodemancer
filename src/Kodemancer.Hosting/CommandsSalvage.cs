using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Hosting;

/// <summary>
/// M3-36 review F-02: a damaged command-lists file rebuilt from what still reads: every pattern of "Runs without asking" and
/// "Never allowed" found in the damaged bytes (a list cut short keeps the patterns before the cut), the mode only when it is
/// <c>allowlist</c> or <c>ask</c> (anything else reads as <c>allowlist</c>, never Full auto), and the marker
/// <see cref="FilePolicyStore.ResetField"/>: until the person changes a list, Full auto stays off, in every mode.
/// </summary>
public static partial class CommandsSalvage
{
    public static byte[] Rebuild(byte[] damaged)
    {
        ArgumentNullException.ThrowIfNull(damaged);
        var text = System.Text.Encoding.UTF8.GetString(damaged);
        var mode = ModeField().Match(text) is { Success: true } m && m.Groups["m"].Value is "ask" ? "ask" : "allowlist";
        var obj = new JsonObject
        {
            ["mode"] = mode,
            [FilePolicyStore.AllowedField] = List(text, FilePolicyStore.AllowedField),
            [FilePolicyStore.DeniedField] = List(text, FilePolicyStore.DeniedField),
            [FilePolicyStore.ResetField] = true,
        };
        return System.Text.Encoding.UTF8.GetBytes(obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>The strings of <paramref name="field"/>'s array, up to its closing bracket or the end of the bytes.</summary>
    private static JsonArray List(string text, string field)
    {
        var list = new JsonArray();
        var start = Regex.Match(text, "\"" + field + "\"\\s*:\\s*\\[", RegexOptions.None, TimeSpan.FromSeconds(1));
        if (!start.Success)
            return list;
        var at = start.Index + start.Length;
        foreach (Match s in StringLiteral().Matches(text, at))
        {
            if (text.AsSpan(at, s.Index - at).IndexOf(']') >= 0)
                break; // the array ended before this string
            at = s.Index + s.Length;
            try
            {
                if (JsonSerializer.Deserialize<string>(s.Value) is { Length: > 0 } pattern)
                    list.Add(pattern);
            }
            catch (JsonException)
            {
                // a broken escape: that pattern is not recovered
            }
        }
        return list;
    }

    [GeneratedRegex("\"(?:[^\"\\\\\\r\\n]|\\\\.)*\"", RegexOptions.None, 1000)]
    private static partial Regex StringLiteral();

    [GeneratedRegex("\"mode\"\\s*:\\s*\"(?<m>[a-z_]+)\"", RegexOptions.None, 1000)]
    private static partial Regex ModeField();
}

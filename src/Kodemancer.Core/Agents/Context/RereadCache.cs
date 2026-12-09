using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Agents.Context;

/// <summary>
/// LTP-029: a whole-file <c>read_file</c> (only <c>path</c>) whose output equals an earlier whole read
/// still present, byte-identical, in history becomes a short marker. Failed and partial reads never
/// serve as a base or a marker. Any other call whose string arguments contain the path invalidates
/// the entry; a summary resets everything.
/// </summary>
public sealed class RereadCache
{
    private readonly Dictionary<string, (string CallId, string Hash)> _entries = new(StringComparer.Ordinal);

    public static string Marker(string path) =>
        $"[{path} has not changed since the last read, and that read is still above in history: use that content]";

    /// <summary>
    /// Called with each executed call and its result, before the result joins the history. Returns the
    /// marker when the read is an unchanged re-read, otherwise null (and records or invalidates).
    /// </summary>
    public string? Observe(ToolCallPart call, string output, bool isError, IReadOnlyList<ChatMessage> history)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(history);
        if (call.Name != "read_file")
        {
            Invalidate(call.ArgumentsJson);
            return null;
        }
        var path = WholeReadPath(call.ArgumentsJson);
        if (path is null || isError || IsPartial(output))
        {
            return null;
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(output)));
        if (_entries.TryGetValue(path, out var known) && known.Hash == hash && StillPresent(history, known.CallId, output))
        {
            return Marker(path);
        }
        _entries[path] = (call.Id, hash);
        return null;
    }

    public void Reset() => _entries.Clear();

    private void Invalidate(string argumentsJson)
    {
        var strings = Strings(argumentsJson);
        foreach (var path in _entries.Keys.Where(p => strings.Any(s => s.Contains(p, StringComparison.Ordinal))).ToList())
        {
            _entries.Remove(path);
        }
    }

    /// <summary>LTP-029: cut markers, the 64 KiB truncation and the "use start_line" footer make a read partial.</summary>
    private static bool IsPartial(string output) =>
        output.Contains("[" + OutputCap.CutPrefix, StringComparison.Ordinal)
        || output.Contains("[output truncated at ", StringComparison.Ordinal)
        || output.Contains("; use start_line/max_lines to read the rest]", StringComparison.Ordinal);

    private static bool StillPresent(IReadOnlyList<ChatMessage> history, string callId, string output) =>
        history.Any(m => m.Role == MessageRole.Tool && m.Parts is [ToolResultPart r] && r.CallId == callId && r.Content == output);

    /// <summary>The normalized path of a read with no range; null for range reads or bad arguments.</summary>
    private static string? WholeReadPath(string argumentsJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1
                || !root.TryGetProperty("path", out var p) || p.ValueKind != JsonValueKind.String)
            {
                return null;
            }
            var path = (p.GetString() ?? "").Replace('\\', '/');
            while (path.StartsWith("./", StringComparison.Ordinal))
            {
                path = path[2..];
            }
            return path.Length == 0 ? null : path;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static List<string> Strings(string argumentsJson)
    {
        var list = new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson);
            Collect(doc.RootElement, list);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            list.Add(argumentsJson); // not JSON: search the raw text
        }
        return list.Select(s => s.Replace('\\', '/')).ToList();
    }

    private static void Collect(JsonElement e, List<string> into)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.String:
                into.Add(e.GetString() ?? "");
                break;
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    Collect(p.Value, into);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    Collect(item, into);
                }
                break;
        }
    }
}

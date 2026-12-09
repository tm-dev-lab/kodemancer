using System.Security.Cryptography;
using System.Text;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Agents;

/// <summary>
/// LTP-030 prompt-cache key: <c>km-&lt;sha256(project path)[12]&gt;-&lt;session id&gt;-&lt;sha256(opening)[8]&gt;</c>.
/// The opening is the leading system messages plus the briefing, text only. Over 64 characters the
/// session id is hashed too. One key per history: a new opening gives a new key.
/// </summary>
public static class PromptCacheKey
{
    public const int MaxLength = 64;

    public static string For(string projectPath, string sessionId, IEnumerable<ChatMessage> history)
    {
        ArgumentNullException.ThrowIfNull(projectPath);
        ArgumentNullException.ThrowIfNull(sessionId);
        var opening = string.Join("\n", Opening(history).Select(m => m.Text));
        var project = Hex(projectPath)[..12];
        var open = Hex(opening)[..8];
        var key = $"km-{project}-{sessionId}-{open}";
        return key.Length <= MaxLength ? key : $"km-{project}-{Hex(sessionId)[..16]}-{open}";
    }

    /// <summary>Leading system messages plus the first user message (the briefing).</summary>
    public static IEnumerable<ChatMessage> Opening(IEnumerable<ChatMessage> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Take(HeadCount(history.ToList()));
    }

    /// <summary>Number of leading messages that compaction, trim and summary never touch (LTP-024, LTP-028, LTP-037).</summary>
    public static int HeadCount(IReadOnlyList<ChatMessage> history)
    {
        ArgumentNullException.ThrowIfNull(history);
        var i = 0;
        while (i < history.Count && history[i].Role == MessageRole.System)
        {
            i++;
        }
        return i < history.Count && history[i].Role == MessageRole.User ? i + 1 : i;
    }

    private static string Hex(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

using System.Globalization;

namespace Kodemancer.Core.Models;

/// <summary>A tool-call id used twice in the history or the response (LTP-009, PRV-058).</summary>
public sealed record DuplicateToolCallId(string Id);

/// <summary>Tool-call id invariants (LTP-009, PRV-058).</summary>
public static class ToolCallIds
{
    /// <summary>An empty or whitespace id was omitted by the provider and needs a synthetic one.</summary>
    public static bool IsMissing(string? id) => string.IsNullOrWhiteSpace(id);

    /// <summary>
    /// Every present call id must be unique across history and response; checked before any tool
    /// runs. Missing ids are ignored here: the loop fills them first.
    /// </summary>
    public static Result<bool, DuplicateToolCallId> CheckUnique(IEnumerable<ChatMessage> history, ChatMessage response)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(response);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var call in history.Append(response).SelectMany(m => m.ToolCalls))
        {
            if (!IsMissing(call.Id) && !seen.Add(call.Id))
            {
                return new DuplicateToolCallId(call.Id);
            }
        }
        return true;
    }
}

/// <summary>
/// Allocates <c>&lt;prefix&gt;-synth-&lt;n&gt;</c> ids. <c>n</c> only increases within one loop run,
/// is never reused, and skips ids already taken (LTP-009, PRV-058). One instance per loop run.
/// </summary>
public sealed class SyntheticToolCallIdAllocator(string prefix)
{
    private long _counter;

    public string Next(IReadOnlySet<string> taken)
    {
        ArgumentNullException.ThrowIfNull(taken);
        while (true)
        {
            _counter++;
            var id = string.Create(CultureInfo.InvariantCulture, $"{prefix}-synth-{_counter}");
            if (!taken.Contains(id))
            {
                return id;
            }
        }
    }
}

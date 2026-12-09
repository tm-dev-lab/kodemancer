using System.Globalization;
using System.Text;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Agents.Context;

/// <summary>Why a summary reply was refused (LTP-036): <c>truncated</c> or <c>empty</c>.</summary>
public sealed record SnapshotFailure(string Reason);

/// <summary>
/// LTP-036/LTP-037 pure parts of the history summary: the request text, the reply validation and the
/// rebuilt history. The loop makes the call (role's own model, no tools) and owns the breaker.
/// </summary>
public static class StateSnapshot
{
    public const int MaxSnapshotBytes = 16 * 1024;
    public const int MaxTouchedFiles = 60;
    public const int MaxPathBytes = 300;

    public const string Request =
        "Write a state snapshot of this session so the work can continue from it after older messages are removed. "
        + "Do not call tools. Use at most 1500 words inside <state_snapshot>...</state_snapshot>, with these sections: "
        + "request_and_goal, technical_decisions, files_and_snippets, errors_and_fixes, current_state, open_items, next_step. "
        + "You may draft in <analysis>...</analysis> first; that draft is discarded.";

    public const string Intro = "[DATA: state snapshot of this session, written by you before older messages were removed]";

    public const string ResumeLine = "Continue from where it stopped; do not comment on the summary and do not start over.";

    private const string Open = "<state_snapshot>";
    private const string Close = "</state_snapshot>";

    /// <summary>The snapshot text, or the failure reason: <c>truncated</c> or <c>empty</c> (LTP-036).</summary>
    public static Result<string, SnapshotFailure> Parse(ModelResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.StopReason == StopReason.MaxTokens)
        {
            return new SnapshotFailure("truncated");
        }
        var text = DropAnalysis(response.Message.Text);
        var open = text.IndexOf(Open, StringComparison.Ordinal);
        string snapshot;
        if (open >= 0)
        {
            var close = text.IndexOf(Close, open, StringComparison.Ordinal);
            if (close < 0)
            {
                return new SnapshotFailure("truncated");
            }
            snapshot = text[(open + Open.Length)..close].Trim();
        }
        else
        {
            snapshot = text.Trim();
        }
        if (Encoding.UTF8.GetByteCount(snapshot) > MaxSnapshotBytes)
        {
            return new SnapshotFailure("truncated");
        }
        return snapshot.Length == 0 ? new SnapshotFailure("empty") : Result.Ok<string, SnapshotFailure>(snapshot);
    }

    /// <summary>LTP-036: the optional analysis draft is discarded; an unclosed one takes the rest of the text.</summary>
    public static string DropAnalysis(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        while (true)
        {
            var open = text.IndexOf("<analysis>", StringComparison.Ordinal);
            if (open < 0)
            {
                return text;
            }
            var close = text.IndexOf("</analysis>", open, StringComparison.Ordinal);
            text = close < 0 ? text[..open] : text[..open] + text[(close + "</analysis>".Length)..];
        }
    }

    /// <summary>
    /// LTP-037 layout: (1) head untouched; (2) one user message with intro, snapshot, touched files and
    /// the resume line; (3) the pending pair: the last assistant message with tool calls and all after
    /// it, or, when the last assistant had no calls, what follows it; (4) the reminder, if any.
    /// </summary>
    public static List<ChatMessage> Rebuild(IReadOnlyList<ChatMessage> history, string snapshot, string touchedFiles, string? reminder)
    {
        ArgumentNullException.ThrowIfNull(history);
        var head = PromptCacheKey.HeadCount(history);
        var result = history.Take(head).ToList();
        var body = new StringBuilder().Append(Intro).Append('\n').Append(snapshot).Append('\n');
        if (touchedFiles.Length > 0)
        {
            body.Append('\n').Append(touchedFiles).Append('\n');
        }
        result.Add(ChatMessage.User(body.Append('\n').Append(ResumeLine).ToString()));
        var last = history.ToList().FindLastIndex(m => m.Role == MessageRole.Assistant);
        if (last >= head)
        {
            var from = history[last].ToolCalls.Count > 0 ? last : last + 1;
            result.AddRange(history.Skip(from).Where(m => !(m.Role == MessageRole.User && m.Text.StartsWith(Intro, StringComparison.Ordinal))));
        }
        if (reminder is not null)
        {
            result.Add(ChatMessage.User(reminder));
        }
        return result;
    }

    /// <summary>
    /// LTP-037 touched-files list: relative paths without <c>..</c>, at most 300 bytes, only files that
    /// still exist (inside the sandbox), with their current size; up to 60 plus "(+N)".
    /// </summary>
    public static string TouchedFiles(IEnumerable<string> paths, PathSandbox sandbox)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(sandbox);
        var lines = new List<string>();
        foreach (var path in paths.Select(p => p.Replace('\\', '/')).Distinct(StringComparer.Ordinal))
        {
            if (path.Length == 0 || Path.IsPathRooted(path) || path.Split('/').Contains("..") || Encoding.UTF8.GetByteCount(path) > MaxPathBytes)
            {
                continue;
            }
            var resolved = sandbox.Resolve(path);
            if (resolved.TryGetValue(out var p) && FileKind.Of(p.Real) == EntryKind.Regular)
            {
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"- {path} ({new FileInfo(p.Real).Length} bytes)"));
            }
        }
        if (lines.Count == 0)
        {
            return "";
        }
        var text = "Files touched in this session (current size):\n" + string.Join('\n', lines.Take(MaxTouchedFiles));
        return lines.Count > MaxTouchedFiles
            ? text + string.Create(CultureInfo.InvariantCulture, $"\n(+{lines.Count - MaxTouchedFiles})")
            : text;
    }
}

/// <summary>
/// LTP-038 context-overflow detection over the closed error vocabulary: HTTP 413, or 400/422 with the
/// code <c>context_length_exceeded</c>, or a stream error with that code. Adapters map provider wording
/// ("prompt is too long", "maximum context"...) to that code, since errors never carry free text (PRV-007).
/// </summary>
public static class ContextOverflow
{
    public const string Code = "context_length_exceeded";

    public static bool Is(ProviderError error) => error switch
    {
        ProviderError.HttpStatus { StatusCode: 413 } => true,
        ProviderError.HttpStatus { StatusCode: 400 or 422, Code.Value: Code } => true,
        ProviderError.BadResponse { Code.Value: Code } => true,
        _ => false,
    };
}

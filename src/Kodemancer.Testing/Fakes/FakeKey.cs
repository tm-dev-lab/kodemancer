using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Models;

namespace Kodemancer.Testing.Fakes;

public enum FakeRole
{
    Unknown,
    Executor,
    Reviewer,
}

/// <summary>
/// M2-14: what a delivery request shows about where the run is, read only from the request, never from a call counter,
/// so a fake keyed on it answers the same after a process restart. Role: the system prompt. Task: the <c># Task &lt;id&gt;:</c>
/// line both the brief and the review facts start with. Attempt: 1 plus the open findings listed (one finding per
/// rejection). Cycle: 2 once the brief carries the last proof failure, else 1. <see cref="Calls"/>: the tools this
/// session already called, in order (the step within the session).
/// </summary>
public sealed partial record FakeKey(FakeRole Role, string TaskId, int Attempt, int Cycle, IReadOnlyList<string> Calls)
{
    public static FakeKey From(ModelRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var system = request.Messages.FirstOrDefault(m => m.Role == MessageRole.System)?.Text ?? "";
        var role = system == ExecutorPrompt.Text ? FakeRole.Executor : system == ReviewerPrompt.Full ? FakeRole.Reviewer : FakeRole.Unknown;
        var brief = Brief(request);
        var task = TaskLine().Match(brief) is { Success: true } m ? m.Groups[1].Value : "";
        var calls = request.Messages.Where(x => x.Role == MessageRole.Assistant).SelectMany(x => x.ToolCalls).Select(c => c.Name).ToList();
        return new(role, task, 1 + OpenFindings(brief).Count, brief.Contains("\n## Last proof failure", StringComparison.Ordinal) ? 2 : 1, calls);
    }

    /// <summary>The first user message: the executor brief or the reviewer facts.</summary>
    public static string Brief(ModelRequest request) =>
        request?.Messages.FirstOrDefault(m => m.Role == MessageRole.User)?.Text.ReplaceLineEndings("\n") ?? "";

    /// <summary>The ids listed under the brief's or the facts' open findings heading.</summary>
    public static IReadOnlyList<string> OpenFindings(string brief) =>
        [.. Section(brief, "## Open findings").Split('\n').Select(l => FindingLine().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value)];

    /// <summary>The numbered acceptance criteria of the brief or the facts.</summary>
    public static int CriteriaCount(string brief) =>
        Section(brief, "## Acceptance criteria").Split('\n').Count(l => NumberedLine().IsMatch(l));

    /// <summary>The text under the first heading that starts with <paramref name="heading"/>, up to the next heading.</summary>
    public static string Section(string text, string heading)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = text.IndexOf("\n" + heading, StringComparison.Ordinal);
        if (start < 0)
            return "";
        var body = text.IndexOf('\n', start + 1);
        var end = body < 0 ? -1 : text.IndexOf("\n## ", body, StringComparison.Ordinal);
        return body < 0 ? "" : end < 0 ? text[body..] : text[body..end];
    }

    [GeneratedRegex(@"^# Task ([^:\s]+):", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex TaskLine();

    [GeneratedRegex(@"^- (\S+) \[[A-Z]+\]", RegexOptions.CultureInvariant)]
    private static partial Regex FindingLine();

    [GeneratedRegex(@"^\d+\. ", RegexOptions.CultureInvariant)]
    private static partial Regex NumberedLine();
}

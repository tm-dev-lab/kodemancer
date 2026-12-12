using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>The panel's Show details: the task, its tries and the engine's facts, never what the panel already says.</summary>
public sealed partial class DecisionPanelViewModel
{
    /// <summary>
    /// M3-22l: a question is quoted on the panel, so Show details does not repeat it, nor add its kind's bare code word ("question"),
    /// which says nothing the title does not.
    /// </summary>
    private static List<string> DetailLines(WaitItem item, WaitFacts? facts, StuckDisplay? stuck)
    {
        var question = item.Kind == WaitKind.Question;
        var lines = new List<string>();
        if (facts is not null)
        {
            lines.Add(NeedsYouText.TaskLine(facts.TaskTitle));
            lines.AddRange(facts.Tries.Select(t => NeedsYouText.TryLine(t.Number, TierWord(t.Tier), t.ModelName ?? t.Model, t.Effort)));
            if (stuck?.Rewrite is { } rewrite)
                lines.Add(rewrite);
            lines.AddRange(facts.OpenFindings.Select(f => ShellText.Join([f.Id, f.Severity.ToString().ToUpperInvariant(), f.Location])));
            // M3-22d: with the failure line on the main path, the block's own detail leaves the view (the log keeps it).
            if (facts.Detail is { Length: > 0 } detail && stuck?.HasFailure != true && !question)
                lines.Add(detail);
            // M3-34: a requested file the engine cannot allow, with its code (the body says it in plain words).
            lines.AddRange(facts.ScopeOffer?.Refused.Select(r => ShellText.Join([r.Path, r.Code])) ?? []);
        }
        if (item.Item is { } waiting && !question)
            lines.Add(stuck is null ? waiting.Code : NeedsYouText.CodeLine(waiting.Code));
        return lines;
    }
}

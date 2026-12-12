using Kodemancer.Core.Delivery.TryIt;

namespace Kodemancer.Presentation.Shell;

/// <summary>M3-22i: how a piece of a sentence is drawn: plain, in mono (a command or an address), or strong ("Nothing to run:").</summary>
public enum TextPartStyle
{
    Plain,
    Code,
    Strong,
}

/// <summary>M3-22i: one piece of a sentence that mixes words and code (the view only draws the pieces, as inline runs).</summary>
public sealed record TextPart(string Text, TextPartStyle Style);

/// <summary>
/// M3-22i (gap5 PlanTryIt, PlanTryItNothing): the plan's "How to try it" row: the planner's one-line summary (its backticked
/// commands in mono; "Nothing to run:" first in strong when there is nothing to run) and the line under it. It stays, read-only,
/// once the plan is approved.
/// </summary>
public sealed record PlanTryIt(IReadOnlyList<TextPart> Parts, string Caption, bool Nothing)
{
    /// <summary>The sentence as one text (Narrator reads it, then "approved with the plan").</summary>
    public string Sentence => string.Concat(Parts.Select(p => p.Text));

    public string Name => ConversationText.HowToTryIt + ": " + Sentence + ", " + ConversationText.ApprovedWithPlan;

    public static PlanTryIt? Of(TryItPlan? plan)
    {
        if (plan is null)
            return null;
        var nothing = plan.Kind == TryItKind.None;
        var summary = nothing ? StripLead(plan.Summary) : plan.Summary;
        IReadOnlyList<TextPart> parts = nothing
            ? [new TextPart(ConversationText.NothingToRunLead, TextPartStyle.Strong), new TextPart(" ", TextPartStyle.Plain), .. Split(summary)]
            : Split(summary);
        return new PlanTryIt(parts, nothing ? ConversationText.TryItConfirms : ConversationText.TryItConfirmsSteps, nothing);
    }

    /// <summary>Backticks mark code: <c>Start it with `npm start`.</c> is plain, code, plain. An unclosed backtick stays as written.</summary>
    public static IReadOnlyList<TextPart> Split(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = new List<TextPart>();
        var pieces = text.Split('`');
        if (pieces.Length % 2 == 0) // an odd number of backticks: not code, the sentence as it is
            return [new TextPart(text, TextPartStyle.Plain)];
        for (var i = 0; i < pieces.Length; i++)
        {
            if (pieces[i].Length > 0)
                parts.Add(new TextPart(pieces[i], i % 2 == 1 ? TextPartStyle.Code : TextPartStyle.Plain));
        }
        return parts;
    }

    /// <summary>The planner may start its summary with the lead the pane already draws ("Nothing to run: …"); it is said once.</summary>
    private static string StripLead(string summary)
    {
        var lead = ConversationText.NothingToRunLead;
        return summary.StartsWith(lead, StringComparison.OrdinalIgnoreCase) ? summary[lead.Length..].TrimStart() : summary;
    }
}

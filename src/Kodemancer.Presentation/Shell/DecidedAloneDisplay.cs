using System.Globalization;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Setup;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>The icon of a "Decided alone" row (gap4/DecidedAlone): the setup's terminal, the refusal's shield, the question's bubble.</summary>
public enum DecisionIcon
{
    Setup,
    Refused,
    Question,
    Files,
    Rewrite,
    Checks,
}

/// <summary>
/// One row of the "Decided alone" flyout: the decision in plain words (<see cref="Lead"/>), the command as the AI ran it in a small
/// mono tag (<see cref="Command"/>, gap4 question 1: only here, the plan's setup row and the stuck panel's failure line), and one muted
/// line with the reason and the time.
/// </summary>
public sealed record DecisionRow(DecisionIcon Icon, string Lead, string? Command, string Sub)
{
    public bool HasCommand => Command is not null;

    /// <summary>What Narrator reads for the row, in reading order.</summary>
    public string Name => ShellText.Join(new[] { Command is null ? Lead : Lead + " " + Command, Sub });
}

/// <summary>
/// M3-22d (gap4/DecidedAlone): what Autonomous mode decided alone for a task, one row per decision, in time order. The chip's count is
/// the number of rows (<see cref="Rows"/> is its only source), so the link and the flyout never differ. The project's setup, run by
/// the app before the tests (approved with the plan, M3-22a), is a row of an Autonomous lane too: the person did not watch it run.
/// The receipt keeps it (<c>Receipt.Setup</c>) beside the decisions. Pure, tested on Linux.
/// </summary>
public static class DecidedAloneDisplay
{
    /// <param name="autonomous">The lane runs on its own; a Guided lane shows only the decisions themselves (none, normally).</param>
    /// <param name="zone">The time zone of the times shown; the computer's own by default.</param>
    public static IReadOnlyList<DecisionRow> Rows(TaskCard card, bool autonomous, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        zone ??= TimeZoneInfo.Local;
        var rows = new List<(DateTimeOffset At, DecisionRow Row)>();
        if (autonomous && card.Setup.Count > 0 && card.LastSetup is { Status: SetupStatus.Passed } setup)
            rows.Add((setup.At, new DecisionRow(DecisionIcon.Setup, AutonomyText.RanTheSetup, string.Join(" · ", card.Setup),
                Timed(AutonomyText.SetupFromPlan, setup.At, zone))));
        rows.AddRange(card.Decisions.Select(d => (d.At, Row(d, zone))));
        return rows.OrderBy(r => r.At).Select(r => r.Row).ToList();
    }

    /// <summary>One decision in plain words; the engine's reason code stays in the receipt.</summary>
    public static DecisionRow Row(AloneDecision decision, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(zone);
        var d = decision.Details;
        string Sub(string text) => Timed(text, decision.At, zone);
        switch (decision.Kind)
        {
            case DecisionKind.CommandDenied:
                return new(DecisionIcon.Refused, AutonomyText.CommandNotAllowed, d.Count > 0 ? d[0] : null, Sub(AutonomyText.RefusedWentOn));
            case DecisionKind.QuestionAnswered:
                var chosen = d.FirstOrDefault(x => x.StartsWith(CarefulAnswer.ChosenPrefix, StringComparison.Ordinal))?[CarefulAnswer.ChosenPrefix.Length..];
                var others = d.Where(x => x.StartsWith(CarefulAnswer.NotTakenPrefix, StringComparison.Ordinal))
                    .Select(x => x[CarefulAnswer.NotTakenPrefix.Length..]).ToList();
                if (chosen is not null)
                    return new(DecisionIcon.Question, AutonomyText.MostCarefulAnswer(chosen), null,
                        Sub(AutonomyText.OtherOptions(others) ?? string.Empty));
                return new(DecisionIcon.Question, AutonomyText.AnsweredItsQuestion + " " + (d.Count > 0 ? d[0] : string.Empty), null,
                    Sub(others.Count > 0 ? AutonomyText.NoOptionFit : AutonomyText.NoOptionsGiven));
            case DecisionKind.ScopeRequested:
                return new(DecisionIcon.Files, AutonomyText.AskedForFiles, Files(d.Skip(1)), Sub(AutonomyText.ReviewerJudges));
            case DecisionKind.ScopeAccepted:
                return new(DecisionIcon.Files, AutonomyText.KeptFilesBeyondPlan, Files(d), Sub(AutonomyText.ReviewerApproved));
            case DecisionKind.TaskRewritten:
                return new(DecisionIcon.Rewrite, AutonomyText.RewroteTask, null, Sub(AutonomyText.OneMoreTry));
            default:
                return new(DecisionIcon.Checks, AutonomyText.RefusedWeakerTests, null, Sub(AutonomyText.RedoneNotIntegrated));
        }
    }

    private static string? Files(IEnumerable<string> paths)
    {
        var list = paths.Where(p => p.Length > 0).ToList();
        return list.Count == 0 ? null : string.Join(", ", list);
    }

    /// <summary>"The project's setup from the plan, before the tests · 14:02" (the time alone when there is no text).</summary>
    private static string Timed(string text, DateTimeOffset at, TimeZoneInfo zone)
    {
        var time = TimeZoneInfo.ConvertTime(at, zone).ToString("HH:mm", CultureInfo.InvariantCulture);
        return text.Length == 0 ? time : text + " · " + time;
    }
}

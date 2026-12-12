using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-22d (gap4/BoardStopped): a feature that stopped on its own keeps its lane while no other feature runs, so the Board never
/// says "No feature is running" beside it. The lane is read-only: the "Stopped" badge, "Ran on its own" in place of the switch,
/// one run line that says why, and the waiting cards dimmed. Its one action is the stopped row's (gap3/Parked), so the lane and
/// that row are never both drawn. Pure, tested on Linux.
/// </summary>
public static class StoppedLaneDisplay
{
    /// <summary>
    /// The feature whose lane the Board keeps: none while a feature is active (it is then a "Stopped, waits for you" row), else the
    /// first stopped feature that still waits for the person, else the first one (answered, it goes on next), in spec order. The
    /// others stay rows under the lane.
    /// </summary>
    public static ParkedFeature? Pick(LaneView? active, IReadOnlyList<ParkedFeature> parked)
    {
        ArgumentNullException.ThrowIfNull(parked);
        if (active is not null || parked.Count == 0)
            return null;
        return parked.FirstOrDefault(p => !p.Answered) ?? parked[0];
    }

    /// <summary>The lane as drawn: the stuck task keeps its Stuck look, the tasks that wait for it are dimmed.</summary>
    public static LaneDisplay Lane(ParkedFeature parked, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(parked);
        var lane = parked.Lane;
        var display = BoardDisplay.Lane(lane, paused: false, zone);
        var (line, tone) = RunLine(parked);
        var cards = display.Cards.Select(c => c.Column == (int)BoardColumn.Ready ? c with { Dimmed = true } : c).ToList();
        return display with
        {
            Cards = cards,
            Running = line,
            RunningTone = tone,
            RunNote = null,
            IsStuck = false, // the stopped border is its own (red-tinted), not the stuck feature's full red
            Stopped = true,
            StoppedNote = parked.Answered ? null : AutonomyText.WorkSoFarKept,
        };
    }

    /// <summary>
    /// "Stopped on its own: task 1 is still stuck after the AI rewrote it" (gap4), or the stopped row's own reason for the other
    /// stops (the spending limit, a step on the computer, another wait), without the progress the lane already shows.
    /// </summary>
    public static (string Line, RunningTone Tone) RunLine(ParkedFeature parked)
    {
        ArgumentNullException.ThrowIfNull(parked);
        var budget = parked.Wait == NeedsYouKind.Budget || parked.Park.Code is RunnerCodes.SpecBudget or RunnerCodes.TaskBudget;
        if (parked.Answered)
            return (budget ? AutonomyText.LimitRaisedGoesOnNext : AutonomyText.AnsweredGoesOnNext, RunningTone.Stopped);
        if (budget)
            return (AutonomyText.StoppedByLimit(parked.Lane.Spend.CapUsd is { } cap ? ShellText.Usd(cap) : null), RunningTone.Waiting);
        return parked.Wait switch
        {
            null => (Number(parked) is { } n ? AutonomyText.StoppedOnItsOwnStuck(n) : AutonomyText.StoppedOnItsOwn, RunningTone.Stuck),
            NeedsYouKind.HostSetup => (AutonomyText.NeedsComputerStep, RunningTone.Waiting),
            { } wait => (BoardText.WaitingFor(BoardText.WaitingWhat(wait)), RunningTone.Waiting),
        };
    }

    /// <summary>The stuck task's number in the plan; null when the park names no task or the task is not on the lane.</summary>
    private static int? Number(ParkedFeature parked) =>
        parked.Park.TaskId is { } id && parked.Lane.Cards.FirstOrDefault(c => c.TaskId == id) is { Number: > 0 } card ? card.Number : null;
}

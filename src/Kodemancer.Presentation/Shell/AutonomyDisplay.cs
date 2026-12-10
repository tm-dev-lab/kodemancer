using System.Globalization;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Presentation.Board;

namespace Kodemancer.Presentation.Shell;

/// <summary>
/// M3-24 (gap3/SpendingWarning): the 80% notice inside the lane. <see cref="Key"/> names the feature and the limit it warns
/// about, so "Got it" hides it until the limit changes (a raised limit warns again at its own 80%), as the engine's
/// <c>spend_limit_80</c> comes once per run.
/// </summary>
/// <param name="CanRaise">Review F-02: "Raise the limit" is offered only when raising the consent can change the limit the run uses.</param>
public sealed record SpendNotice(string Key, string SpecId, string Title, string Body, bool CanRaise);

/// <summary>
/// M3-24 review F-02: what the raise flyout raises. <see cref="FromUsd"/> is the consent's own recorded limit (never the
/// limit shown, which can be the run's cap), so a raise never lowers it and never adds one; <see cref="CeilingUsd"/> is the
/// run's own cap, the most a raise can take effect up to (null: none).
/// </summary>
public sealed record RaiseFigures(decimal FromUsd, decimal? CeilingUsd);

/// <summary>Why a feature stopped on its own, as its row's edge and icon: the spending limit (amber coin), stuck (red), waiting (amber).</summary>
public enum ParkedTone
{
    Budget,
    Stuck,
    Waiting,
}

/// <summary>
/// M3-24 (gap3/Parked): a row of "Stopped, waits for you": the feature by its name, the reason in one line and its one action.
/// Only "Raise the limit" acts here; "See what's stuck" (M3-10's stuck panel) and "Set up your computer" (M3-11) are drawn
/// disabled until those panels exist, as the queue rows' Open is until M3-14. A row is a Border (no automation peer), so
/// Narrator reads its texts in order and the button carries <see cref="ActionName"/>.
/// </summary>
/// <param name="Key">The spec id (never shown).</param>
/// <param name="Action">The row's one action; null once the feature was answered ("Limit raised · goes on next").</param>
public sealed record ParkedRow(string Key, string Title, string Reason, ParkedTone Tone, string? Action, bool ActionEnabled)
{
    public bool HasAction => Action is not null;

    /// <summary>"Raise the limit for Export invoices as CSV".</summary>
    public string ActionName => AutonomyText.ActionFor(Action ?? string.Empty, Title);

    /// <summary>The raise flyout's figures: what the feature has spent and the limit it stopped at.</summary>
    public decimal SpentUsd { get; init; }

    public decimal? LimitUsd { get; init; }

    /// <summary>Review F-02: what a raise raises; null when no raise can take effect (the action is then off).</summary>
    public RaiseFigures? Raise { get; init; }

    /// <summary>The task the spending limit stopped, whose wait "Raise to $X and continue" answers; null otherwise.</summary>
    public string? WaitingTask { get; init; }
}

/// <summary>M3-24 UI part B: the 80% notice and the stopped features as display records. Pure, tested on Linux.</summary>
public static class AutonomyDisplay
{
    /// <summary>The engine's threshold (<c>TaskRun.Spent</c>: <c>spend_limit_80</c> at 80% of the limit).</summary>
    public const double WarnFraction = 0.8;

    /// <summary>
    /// The notice for the active lane: an Autonomous feature (its own consent) with a set limit, at or above 80% of it and not
    /// yet stopped by it; null otherwise (owner: no limit by default, and then no notice). <paramref name="engineLimit"/> is the
    /// limit a live <c>SpendLimitWarning</c> named for this feature, so a run hosted in the app warns before the next reload.
    /// </summary>
    public static SpendNotice? Notice(LaneView lane, decimal? engineLimit = null)
    {
        ArgumentNullException.ThrowIfNull(lane);
        if (lane.Consent is null || (lane.Spend.CapUsd ?? engineLimit) is not { } cap || cap <= 0)
            return null;
        var fraction = (double)(lane.Spend.Usd / cap);
        if (fraction >= 1 || (fraction < WarnFraction && engineLimit != cap))
            return null;
        var limit = ShellText.Usd(cap);
        var body = RunCapBinds(lane) ? AutonomyText.NoticeBody(limit) + " " + AutonomyText.LimitSetAtOpen : AutonomyText.NoticeBody(limit);
        return new SpendNotice(lane.SpecId + "|" + cap.ToString(CultureInfo.InvariantCulture), lane.SpecId,
            AutonomyText.NoticeTitle(lane.Title, limit), body, RaiseFor(lane) is not null);
    }

    /// <summary>
    /// Review F-02: a raise saves the feature's consent again, so it takes effect only when that consent's own limit is the
    /// one that binds: set, and below the run's own cap (or no run cap). The run's cap at or below it (the launch's
    /// <c>--spend-cap</c>), or a consent without a limit, leaves nothing a raise could change: null.
    /// </summary>
    public static RaiseFigures? RaiseFor(LaneView lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        if (lane.Consent?.SpendLimitUsd is not { } own || (lane.Spend.RunCapUsd is { } run && run <= own))
            return null;
        return new RaiseFigures(own, lane.Spend.RunCapUsd);
    }

    /// <summary>Review F-02: the run's own cap is the limit in force (none on the consent, or the consent's is not below it).</summary>
    public static bool RunCapBinds(LaneView lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        return lane.Spend.RunCapUsd is { } run && (lane.Consent?.SpendLimitUsd is not { } own || run <= own);
    }

    public static IReadOnlyList<ParkedRow> Parked(IReadOnlyList<ParkedFeature> parked)
    {
        ArgumentNullException.ThrowIfNull(parked);
        return parked.Select(Row).ToList();
    }

    public static ParkedRow Row(ParkedFeature parked)
    {
        ArgumentNullException.ThrowIfNull(parked);
        var lane = parked.Lane;
        var delivered = BoardText.Delivered(lane.Delivered, lane.Total);
        var budget = parked.Wait == NeedsYouKind.Budget || parked.Park.Code is RunnerCodes.SpecBudget or RunnerCodes.TaskBudget;
        var limit = lane.Spend.CapUsd is { } cap ? ShellText.Usd(cap) : null;
        if (parked.Answered)
        {
            return new ParkedRow(lane.SpecId, lane.Title, budget ? AutonomyText.LimitRaisedGoesOnNext : AutonomyText.AnsweredGoesOnNext,
                budget ? ParkedTone.Budget : ParkedTone.Waiting, null, false);
        }
        if (budget)
        {
            // Review F-02: the action is on only when a raise can take effect; when the run's own cap binds the row says why.
            var raise = RaiseFor(lane);
            var reason = RunCapBinds(lane)
                ? ShellText.Join([AutonomyText.ReachedLimit(limit), AutonomyText.LimitSetAtOpenShort, delivered, AutonomyText.WorkSoFarKept])
                : ShellText.Join([AutonomyText.ReachedLimit(limit), delivered, AutonomyText.WorkSoFarKept]);
            return new ParkedRow(lane.SpecId, lane.Title, reason, ParkedTone.Budget, AutonomyText.RaiseTheLimit, raise is not null)
            {
                SpentUsd = lane.Spend.Usd,
                LimitUsd = lane.Spend.CapUsd,
                Raise = raise,
                WaitingTask = parked.Wait == NeedsYouKind.Budget ? parked.Park.TaskId : null,
            };
        }
        return parked.Wait switch
        {
            null => new ParkedRow(lane.SpecId, lane.Title, ShellText.Join([AutonomyText.StillStuck, delivered]), ParkedTone.Stuck,
                AutonomyText.SeeWhatsStuck, false),
            NeedsYouKind.HostSetup => new ParkedRow(lane.SpecId, lane.Title, ShellText.Join([AutonomyText.NeedsComputerStep, delivered]),
                ParkedTone.Waiting, AutonomyText.SetUpComputer, false),
            { } wait => new ParkedRow(lane.SpecId, lane.Title, ShellText.Join([BoardText.WaitingFor(BoardText.WaitingWhat(wait)), delivered]),
                ParkedTone.Waiting, AutonomyText.SeeWhatsStuck, false),
        };
    }
}

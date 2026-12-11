using System.Globalization;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;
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
/// <param name="CeilingFromSettings">M3-15: the ceiling is the project's limit from Settings, not the launch's cap.</param>
public sealed record RaiseFigures(decimal FromUsd, decimal? CeilingUsd, bool CeilingFromSettings = false);

/// <summary>Why a feature stopped on its own, as its row's edge and icon: the spending limit (amber coin), stuck (red), waiting (amber).</summary>
public enum ParkedTone
{
    Budget,
    Stuck,
    Waiting,
}

/// <summary>
/// M3-24 (gap3/Parked): a row of "Stopped, waits for you": the feature by its name, the reason in one line and its one action.
/// "Raise the limit" and (M3-10) "See what's stuck", which opens the item in Needs you, act here; "Set up your computer" (M3-11) is drawn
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

    /// <summary>M3-11: the action is "Set up your computer", which opens the host-setup page.</summary>
    public bool OpensSetup { get; init; }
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
        var body = NoRaiseReason(lane) is { } why ? AutonomyText.NoticeBody(limit) + " " + why : AutonomyText.NoticeBody(limit);
        return new SpendNotice(lane.SpecId + "|" + cap.ToString(CultureInfo.InvariantCulture), lane.SpecId,
            AutonomyText.NoticeTitle(lane.Title, limit), body, RaiseFor(lane) is not null);
    }

    /// <summary>
    /// Review F-02: a raise saves the feature's consent again, so it takes effect only when that consent's own limit is the
    /// one that binds: set, and below the run's own cap (or no run cap). The run's cap at or below it (the launch's
    /// <c>--spend-cap</c> or Settings' limit), or a consent without a limit, leaves nothing a raise could change: null.
    /// M3-15: a project's consent is never raised from a lane (follow-up a: the limit belongs to the project's yes), and a run
    /// cap at or below the money spent leaves no valid new limit (follow-up b).
    /// </summary>
    public static RaiseFigures? RaiseFor(LaneView lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        if (lane.Consent is not { Scope: ConsentScope.Feature, SpendLimitUsd: { } own } || (lane.Spend.RunCapUsd is { } run && (run <= own || run <= lane.Spend.Usd)))
            return null;
        return new RaiseFigures(own, lane.Spend.RunCapUsd, lane.Spend.RunCapFromSettings);
    }

    /// <summary>
    /// M3-15 (follow-ups a and b): why a feature with a spending limit offers no raise, in one plain sentence; null when it
    /// offers one or has no limit. The project's yes owns its limit; a run cap that binds, or that the spend already reached,
    /// was set in Settings or when Kodemancer was opened.
    /// </summary>
    public static string? NoRaiseReason(LaneView lane)
    {
        ArgumentNullException.ThrowIfNull(lane);
        if (lane.Spend.CapUsd is null || RaiseFor(lane) is not null)
            return null;
        if (RunCapBinds(lane) || lane.Spend.RunCapUsd is { } run && run <= lane.Spend.Usd)
            return lane.Spend.RunCapFromSettings ? AutonomyText.LimitSetInSettings : AutonomyText.LimitSetAtOpen;
        return lane.Consent is { Scope: ConsentScope.Project } ? AutonomyText.LimitIsProjects : null;
    }

    /// <summary><see cref="NoRaiseReason"/> as a part of a stopped row's reason line.</summary>
    private static string? NoRaiseShort(LaneView lane) => NoRaiseReason(lane) switch
    {
        null => null,
        AutonomyText.LimitSetInSettings => AutonomyText.LimitSetInSettingsShort,
        AutonomyText.LimitSetAtOpen => AutonomyText.LimitSetAtOpenShort,
        _ => AutonomyText.LimitIsProjectsShort,
    };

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
            // Review F-02: the action is on only when a raise can take effect; otherwise the row says why (M3-15 follow-up a).
            var raise = RaiseFor(lane);
            var reason = NoRaiseShort(lane) is { } why
                ? ShellText.Join([AutonomyText.StoppedByLimit(limit), why, delivered, AutonomyText.WorkSoFarKept])
                : ShellText.Join([AutonomyText.StoppedByLimit(limit), delivered, AutonomyText.WorkSoFarKept]);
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
            // M3-10: "See what's stuck" opens the item in Needs you; (M3-11) "Set up your computer" opens the step's page.
            null => new ParkedRow(lane.SpecId, lane.Title, ShellText.Join([AutonomyText.StillStuck, delivered]), ParkedTone.Stuck,
                AutonomyText.SeeWhatsStuck, true),
            NeedsYouKind.HostSetup => new ParkedRow(lane.SpecId, lane.Title, ShellText.Join([AutonomyText.NeedsComputerStep, delivered]),
                ParkedTone.Waiting, AutonomyText.SetUpComputer, true) { OpensSetup = true }, // M3-11: the step's own page
            { } wait => new ParkedRow(lane.SpecId, lane.Title, ShellText.Join([BoardText.WaitingFor(BoardText.WaitingWhat(wait)), delivered]),
                ParkedTone.Waiting, AutonomyText.SeeWhatsStuck, true),
        };
    }
}

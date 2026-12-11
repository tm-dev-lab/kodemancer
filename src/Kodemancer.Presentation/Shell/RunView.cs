using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>M3-28: what the run the app hosts is doing, as the title bar, the Pause and the Board show it over the snapshot.</summary>
public enum RunActivity
{
    /// <summary>No run is hosted (or none is live): the snapshot alone says what is going on.</summary>
    None,

    /// <summary>The session is composing the run (reading the plan and the settings, binding the AI services).</summary>
    Starting,

    /// <summary>The run is live in the app.</summary>
    Building,

    /// <summary>The live run waits for an answer to a command (M3-10 draws the panel; nothing is denied by itself).</summary>
    WaitingForYou,

    /// <summary>The run was asked to stop (Pause or close) and finishes its current step.</summary>
    Stopping,

    /// <summary>Another process (the command line) holds the project's run; the app starts nothing meanwhile (M2-29).</summary>
    Elsewhere,

    /// <summary>The run could not start or failed; <see cref="RunView.Problem"/> says why, with one next action (Try again).</summary>
    Failed,
}

/// <summary>M3-28: the hosted run as the shell draws it. <see cref="Approvals"/> counts the commands waiting for an answer now.</summary>
public sealed record RunView(RunActivity Activity, PresentationError? Problem, int Approvals)
{
    public static readonly RunView None = new(RunActivity.None, null, 0);

    /// <summary>
    /// M3-28 (owner: opening a project never starts spending by itself): nothing runs, and a feature left part-way or one
    /// approved earlier is ready to go on with one click, Continue. Never while paused (Resume says it), while the command line
    /// holds the run, or after a failure (Try again says it).
    /// </summary>
    public bool CanContinue { get; init; }

    /// <summary>Something runs or is about to: the Pause is offered.</summary>
    public bool IsLive => Activity is RunActivity.Starting or RunActivity.Building or RunActivity.WaitingForYou;

    /// <summary>The harness's word (scene report): empty, <c>ready</c> (Continue is offered), <c>starting</c>, <c>building</c>, <c>waiting</c>, <c>stopping</c>, <c>elsewhere</c>, <c>failed</c>.</summary>
    public string Word => Activity switch
    {
        RunActivity.None => CanContinue ? "ready" : string.Empty,
        RunActivity.WaitingForYou => "waiting",
        _ => Activity.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// What Continue would start, from the snapshot: the active feature when it stopped part-way (no live run, nothing waits
    /// for the human: Needs you answers a blocked or waiting one), else, with none active, an approved feature in line or a
    /// stopped one already answered (it goes on next, M3-24).
    /// </summary>
    public static bool ReadyToContinue(ProjectSnapshot? snapshot) => snapshot switch
    {
        null => false,
        { Active: { } lane } => !lane.RunElsewhere && lane.Status != Core.Delivery.SpecStatus.Completed
            && lane.Running?.Kind is null or RunningKind.Stopped,
        _ => snapshot.Queue.Any(q => q.Status == QueueStatus.Approved) || snapshot.Parked.Any(p => p.Answered),
    };

    /// <summary>
    /// The session's status, the commands waiting in its broker and the snapshot's lane: a refusal by the project lock and a
    /// live lock another process holds read as <see cref="RunActivity.Elsewhere"/>; a pause, a switch back to Guided or a close
    /// is never a failure; any other coded error is <see cref="RunActivity.Failed"/>.
    /// </summary>
    public static RunView For(SessionStatus? status, int approvals, LaneView? lane)
    {
        var elsewhere = lane is { RunElsewhere: true };
        if (status is null)
            return elsewhere ? new(RunActivity.Elsewhere, null, 0) : None;
        switch (status.Phase)
        {
            case SessionPhase.Opening:
                return new(RunActivity.Starting, null, 0);
            case SessionPhase.Running or SessionPhase.CloseRequested:
                return new(approvals > 0 ? RunActivity.WaitingForYou : RunActivity.Building, null, approvals);
            case SessionPhase.Cancelling:
                return new(RunActivity.Stopping, null, approvals);
        }
        if (elsewhere)
            return new(RunActivity.Elsewhere, null, 0);
        if (status.Error is { } error)
        {
            if (RunText.IsElsewhere(error.Code))
                return lane is { Running.Kind: RunningKind.Running } ? new(RunActivity.Elsewhere, null, 0) : None;
            return RunText.IsQuiet(error.Code) ? None : new(RunActivity.Failed, new PresentationError(error.Code, error.Detail), 0);
        }
        return None;
    }
}

/// <summary>
/// M3-28 (M3-24 follow-up c): the run cap from one source. The Board's snapshot and the hosted session read the same launch cap
/// (<c>--spend-cap</c>) and the same Settings limit per feature: the snapshot takes the smaller of the two for the lane; the
/// session hands the launch cap to <see cref="DeliveryService.Prepare"/>, which applies the Settings limit and the covering
/// consent's (<see cref="AutonomyConsents.EffectiveCap"/>) exactly as for the command line, and its queue reads the same rule.
/// </summary>
public sealed class RunCaps(decimal? launchCapUsd, Func<string, decimal?> settingsCap)
{
    private readonly Func<string, decimal?> _settingsCap = settingsCap ?? throw new ArgumentNullException(nameof(settingsCap));

    /// <summary>The cap the app was opened with, for every feature; null is no cap (owner: none by default).</summary>
    public decimal? LaunchCapUsd { get; } = launchCapUsd;

    /// <summary>The project's "For each feature" limit from Settings, read now (null: none, or the file is damaged).</summary>
    public decimal? SettingsCapUsd(string root) => _settingsCap(root);

    /// <summary>The cap of one run before the consent: the smaller of the launch cap and the Settings limit.</summary>
    public decimal? RunCapUsd(string root) => ProjectSettingsStore.Min(LaunchCapUsd, SettingsCapUsd(root));

    /// <summary>The Board's reading options for <paramref name="root"/>.</summary>
    public SnapshotOptions Snapshot(string root) => new() { CapUsd = LaunchCapUsd, SettingsCapUsd = () => SettingsCapUsd(root) };

    /// <summary>
    /// A hosted run's settings: the launch cap; Prepare adds the Settings limits and the consent, as for the command line.
    /// M3-13 review F-05: the app always runs the final check (BLUEPRINT §4 step 5, frame 7); the command line asks for it with
    /// <c>--final-verification</c>.
    /// </summary>
    public DeliverySettings Settings(string specId) => new(specId) { MaxUsd = LaunchCapUsd, FinalVerification = true };
}

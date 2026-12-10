using Kodemancer.Core.Catalog;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Session;

/// <summary>
/// M3-07: where a <see cref="ProjectSession"/> stands. The close-while-running dialog (M3-00b, view in a later task) binds to
/// <see cref="CloseRequested"/> (shown) and <see cref="Cancelling"/> (the run is stopping at its next safe point).
/// <code>
/// NotOpened --Open--&gt; Opening --active spec--&gt; Running --run ends--&gt; Idle --Start--&gt; Opening ...
///                     Opening --nothing active, refused, not ready, fault--&gt; Idle
/// Opening|Running --RequestClose--&gt; CloseRequested --KeepRunning--&gt; (back) | --ConfirmClose--&gt; Cancelling --run ends--&gt; Closed
/// CloseRequested --run ends by itself--&gt; Closed;  NotOpened|Idle --RequestClose--&gt; Closed;  any --DisposeAsync--&gt; Closed
/// </code>
/// </summary>
public enum SessionPhase
{
    /// <summary>Created; nothing read yet.</summary>
    NotOpened,

    /// <summary>Background work before the run: the active spec is looked up, the run is composed (config, models).</summary>
    Opening,

    /// <summary>Open, no run live: nothing was active, the last run ended, or it was refused or failed (<see cref="SessionStatus.Error"/>).</summary>
    Idle,

    /// <summary>The runner reconciles (M2-12) and resumes the spec on a background task.</summary>
    Running,

    /// <summary>The window asked to close while work is live; waits for <see cref="ProjectSession.ConfirmClose"/> or <see cref="ProjectSession.KeepRunning"/>.</summary>
    CloseRequested,

    /// <summary>Close confirmed: the run is cancelled and stops at its next safe point (an integration is never cut, DLV-068).</summary>
    Cancelling,

    /// <summary>Terminal: nothing runs and nothing more is raised. The next open recovers through the reconciler.</summary>
    Closed,
}

/// <summary>A coded error state (premium bar 3). <see cref="ActiveSpecId"/> names the spec that holds the project (M2-29) on a refusal.</summary>
public sealed record SessionError(string Code, string Detail, string? ActiveSpecId = null)
{
    public override string ToString() => $"{Code}: {Detail}";
}

/// <summary>
/// What the app binds to, raised through <see cref="IUiDispatcher"/> on every change. <see cref="SpecId"/> is the spec being
/// (or last) delivered; <see cref="LastReport"/> is how its last run ended (codes, never display words).
/// </summary>
public sealed record SessionStatus(SessionPhase Phase, string? SpecId, RunReport? LastReport, SessionError? Error, int Version)
{
    /// <summary>Whether a background task is live (the close dialog is needed).</summary>
    public bool IsBusy => Phase is SessionPhase.Opening or SessionPhase.Running or SessionPhase.CloseRequested or SessionPhase.Cancelling;

    /// <summary>
    /// M3-24 (9): the project is paused (<see cref="ProjectSession.Pause"/>): a live run stops at its next safe point, nothing
    /// starts and the queue does not move until <see cref="ProjectSession.Resume"/>.
    /// </summary>
    public bool Paused { get; init; }
}

/// <summary>Stable codes of <see cref="SessionError"/>; a refusal keeps Core's code (<c>lock_held</c>, <c>another_feature_active</c>).</summary>
public static class SessionCodes
{
    /// <summary>An exception escaped the run: logged under <c>.kodemancer/logs/app/</c>; the next open reconciles.</summary>
    public const string Faulted = "session_faulted";

    /// <summary>The run could not be composed (spec, config, a tier that does not bind); the detail says what.</summary>
    public const string NotReady = "delivery_not_ready";

    /// <summary>The call does not apply in the current phase (e.g. Start while a run is live); nothing changed.</summary>
    public const string WrongPhase = "session_wrong_phase";

    /// <summary>A notification could not be queued on the UI thread (logged; the run went on).</summary>
    public const string DispatchFailed = "dispatch_failed";

    /// <summary>A subscriber threw on the UI thread (logged; the next notifications still go out).</summary>
    public const string ListenerFailed = "session_listener_failed";

    /// <summary>The codes of a run refused by the project lock (M2-29): another run, the CLI's or another window's, holds it.</summary>
    public static bool IsRefusal(string code) => code is DeliveryCodes.LockHeld or RunnerCodes.AnotherFeatureActive;
}

/// <summary>What a <see cref="ProjectSession"/> is built with.</summary>
public sealed record ProjectSessionOptions
{
    /// <summary>The process seams (keys, backends in tests, local data folder).</summary>
    public required HostContext Host { get; init; }

    public required IUiDispatcher Dispatcher { get; init; }

    /// <summary>The config file; null resolves it as the CLI does.</summary>
    public string? ConfigPath { get; init; }

    public Func<ModelCatalog> Catalog { get; init; } = DefaultCatalog;

    /// <summary>The run settings of a spec (autonomy, cap, command mode): chosen in the app, not stored on disk.</summary>
    public Func<string, DeliverySettings> Settings { get; init; } = spec => new DeliverySettings(spec);

    /// <summary>Process identity for the active-spec lookup; the runner keeps its own system probe.</summary>
    public IProcessProbe Probe { get; init; } = new SystemProcessProbe();

    /// <summary>The bundled snapshot, or the empty catalog when it cannot be read (models still bind from the config).</summary>
    public static ModelCatalog DefaultCatalog() => ModelCatalog.LoadSnapshot().TryGetValue(out var catalog) ? catalog : ModelCatalog.Empty;
}

using System.Diagnostics;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Permissions;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Session;

/// <summary>The background side of <see cref="ProjectSession"/>: pick the spec, compose and run it, map the end to a status.</summary>
public sealed partial class ProjectSession
{
    private readonly Lock _logGate = new();
    private SessionLog? _log;

    /// <summary>
    /// The whole background task. Nothing escapes it: a refusal or a run that cannot be composed is a coded error, a
    /// cancellation the session asked for is a close, and any other exception is <see cref="SessionCodes.Faulted"/>, logged.
    /// The runner's own locks are released by its <c>using</c> whatever happens, so the next open reconciles (M2-12).
    /// </summary>
    private async Task BodyAsync(string? requested, bool queue, bool resumeActive, CancellationToken ct)
    {
        var spec = requested;
        RunReport? report = null;
        SessionError? error = null;
        try
        {
            if (spec is null && resumeActive)
                (spec, error) = ActiveSpec();
            if (spec is null && error is null && queue)
                spec = FirstQueued();
            while (spec is not null && error is null)
            {
                (report, error) = await RunSpecAsync(spec, ct).ConfigureAwait(false);
                if (error is not null || ct.IsCancellationRequested || NextQueued(spec, report) is not { } next || !Continue(next))
                    break;
                spec = next;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The close the user confirmed reached a cancellable wait: a close, not a fault (the report stays null).
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = new SessionError(SessionCodes.Faulted, $"{ex.GetType().Name}: {SecretRedactor.Redact(ex.Message)}");
            Log(SessionCodes.Faulted, ex, spec);
        }
        finally
        {
            End(spec, report, error);
        }
    }

    /// <summary>
    /// The project's active spec (M2-29) to resume, or none. One already running (the CLI, another window) is refused before
    /// anything is composed; the runner's lock would refuse it anyway, this only answers sooner.
    /// </summary>
    private (string? Spec, SessionError? Error) ActiveSpec()
    {
        var active = ProjectGate.FindActive(_paths, null, _options.Probe);
        if (!active.TryGetValue(out var found))
            return (null, new SessionError(active.Error.Code, active.Error.Detail));
        if (found is null)
            return (null, null);
        if (found.Status == FeatureActivity.Running)
        {
            return (found.SpecId, new SessionError(DeliveryCodes.LockHeld,
                $"spec '{found.SpecId}' is being delivered by another run (the command line or another window); one run at a time per project",
                found.SpecId));
        }
        return (found.SpecId, null);
    }

    /// <summary>
    /// M3-08: after <paramref name="spec"/> reached COMPLETED and its hand-off was delivered or (M3-13 review round 2) held off
    /// the base branch by its final check (listed in Needs you), or (M3-24) an Autonomous run parked it, the next approved feature in
    /// queue order, or null. A hand-off that was not delivered holds the queue (the user has to bring the work in first; the
    /// finished feature's report stays as the session's last report). An active feature (BLOCKED, waiting for the human,
    /// another run) holds it too. A queue that cannot be read starts nothing and is logged.
    /// </summary>
    private string? NextQueued(string spec, RunReport? report)
    {
        // M3-24 (7): an Autonomous feature parked in Needs you lets the queue go on (Guided and Supervised never park).
        var parked = report?.Parked is not null && new StateStore(_paths).Load(spec).TryGetValue(out var p) && p.State is { } ps && ProjectGate.IsParked(ps);
        if (!parked && report is not { End: RunEnd.Completed, Handoff: { IsDelivered: true } or { IsHeld: true } })
            return null;
        if (!parked && (!new StateStore(_paths).Load(spec).TryGetValue(out var s) || s.State is not { Status: SpecStatus.Completed }))
            return null;
        return Queued(spec);
    }

    /// <summary>M3-28: with nothing active, the next approved feature in queue order (the app's start); none while paused.</summary>
    private string? FirstQueued() => Status.Paused || ProjectPause.IsPaused(_paths) ? null : Queued(null);

    private string? Queued(string? after)
    {
        // Review F-01: an answered stopped feature is judged with the cap its next run would get (the session's own settings).
        // M3-15: with the project's limit from Settings, as Prepare will apply it (an unreadable file: the run cap alone; Prepare refuses).
        var limit = ProjectSettingsStore.Load(_options.Host, Root).TryGetValue(out var project) ? project.Settings.FeatureLimitUsd : null;
        var next = QueueOrder.NextApproved(_paths, _options.Probe, id => ProjectSettingsStore.Min(_options.Settings(id).MaxUsd, limit));
        if (next.TryGetValue(out var id))
            return id;
        Log(next.Error.Code, new IOException(next.Error.Detail), after);
        return null;
    }

    private async Task<(RunReport? Report, SessionError? Error)> RunSpecAsync(string spec, CancellationToken ct)
    {
        var listeners = new DeliveryListeners { Events = _relay, Human = _broker, Permissions = _permissions };
        // M3-24: the switch drives the mode; the consent is read at every run start (a chained feature included), so a consent
        // withdrawn during a run applies when the next run starts.
        var settings = AutonomyConsents.FollowConsent(_paths, _options.Settings(spec));
        var prepared = DeliveryService.Prepare(_options.Host, Root, settings, _options.ConfigPath, _options.Catalog, listeners);
        if (!prepared.TryGetValue(out var delivery)) // M3-24: a coded refusal (paused, no consent) keeps its code
            return (null, new SessionError(prepared.Error.Code == HostingError.Invalid ? SessionCodes.NotReady : prepared.Error.Code, prepared.Error.Message));
        using (delivery)
        {
            if (ct.IsCancellationRequested || !EnterRunning(spec))
                return (null, null);
            // Reconcile (Git wins over the disk, M2-12), then resume: both inside the runner, under its locks.
            var report = await delivery.RunAsync(ct).ConfigureAwait(false);
            if (report.End == RunEnd.Stopped && SessionCodes.IsRefusal(report.Code))
                return (report, new SessionError(report.Code, report.Detail, Holder(spec, report.Code)));
            return (report, null);
        }
    }

    /// <summary>
    /// The spec that holds the project for a refusal: the one whose run lock is live (the same spec for a plain
    /// <c>lock_held</c>), else the other active spec (<c>another_feature_active</c> of a BLOCKED or waiting feature).
    /// </summary>
    private string? Holder(string spec, string code)
    {
        if (LiveSpec() is { } live)
            return live;
        return code == RunnerCodes.AnotherFeatureActive && ProjectGate.FindActive(_paths, spec, _options.Probe).TryGetValue(out var other)
            ? other?.SpecId
            : null;
    }

    private string? LiveSpec()
    {
        try
        {
            return Directory.Exists(_paths.StateDir)
                ? Directory.EnumerateFiles(_paths.StateDir, "*.lock").Select(Path.GetFileNameWithoutExtension).OfType<string>()
                    .Where(DeliveryIds.IsValid).Order(StringComparer.Ordinal)
                    .FirstOrDefault(id => RunLock.IsLive(_paths.LockFile(id), _options.Probe))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log(DeliveryCodes.IoError, ex, null);
            return null; // the refusal keeps its code and detail; only the name is missing
        }
    }

    /// <summary>
    /// Traced, and written to <c>.kodemancer/logs/app/session/</c> (git-ignored, M2-13 F-02; secrets redacted by
    /// <see cref="SessionLog"/>). The log file is created on the first problem only.
    /// </summary>
    private void Log(string code, Exception ex, string? spec)
    {
        Trace.TraceError($"{code}{(spec is null ? "" : $" [{spec}]")}: {ex.GetType().Name}: {SecretRedactor.Redact(ex.Message)}");
        lock (_logGate)
        {
            _log ??= SessionLogs.For(_paths, "app", "session");
            _log.Write("session_error", ("code", code), ("spec", spec), ("exception", ex.ToString()));
        }
    }

    private void DisposeLog()
    {
        lock (_logGate)
        {
            if (_log is { } log && !ReferenceEquals(log, SessionLog.Disabled))
                log.Dispose(); // the shared disabled log is never ours to close
            _log = null;
        }
    }
}

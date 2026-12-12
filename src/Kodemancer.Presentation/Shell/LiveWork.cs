using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Models;

namespace Kodemancer.Presentation.Shell;

/// <summary>Who works on a task now: the builder, the reviewer, or the app running the proof (no model).</summary>
public enum WorkingRole
{
    Builder,
    Testing,
    Reviewer,
}

/// <summary>One step of a session: a tool call's kind (or the session's start), the proof line it runs, and when it began.</summary>
public sealed record LiveStep(StepKind Kind, int? ProofIndex, DateTimeOffset At)
{
    /// <summary>The session's own start ("Started from the task and its proof"), before any tool call.</summary>
    public bool IsStart { get; init; }
}

/// <summary>
/// M3-22j: the session working on one task as the hosted run's events told it: who, on which model and effort, with which skills,
/// since when, and its steps (newest last; a run of the same step is one step). Immutable.
/// </summary>
public sealed record LiveSession(WorkingRole Role, int Attempt, DateTimeOffset StartedAt, IReadOnlyList<LiveStep> Steps)
{
    public string? Model { get; init; }

    public string? ModelName { get; init; }

    public Effort? Effort { get; init; }

    public Tier? Tier { get; init; }

    public IReadOnlyList<string> Skills { get; init; } = [];

    /// <summary>The step it is on now; null before the first.</summary>
    public LiveStep? Current => Steps.Count > 0 ? Steps[^1] : null;

    /// <summary>The steps before the current one, newest first, at most <paramref name="count"/>.</summary>
    public IReadOnlyList<LiveStep> Earlier(int count) => Steps.Count <= 1 ? [] : Steps.Take(Steps.Count - 1).Reverse().Take(count).ToList();

    /// <summary>The steps kept: the flyout shows three earlier ones and the current; older ones are only in the log.</summary>
    internal const int Kept = 8;

    internal LiveSession With(LiveStep step)
    {
        if (Current is { IsStart: false } last && last.Kind == step.Kind && last.ProofIndex == step.ProofIndex)
            return this; // the same step again: it goes on ("for 6 s" keeps counting)
        var steps = Steps.Count >= Kept ? Steps.Skip(Steps.Count - Kept + 1) : Steps;
        return this with { Steps = [.. steps, step] };
    }
}

/// <summary>
/// M3-22j: the live sessions of the hosted run's tasks, from its events (<see cref="SessionStarted"/>, <see cref="SessionStep"/>,
/// the task's <see cref="ProofEntryStarted"/>, timed on <paramref name="time"/>), keyed by feature and task. After a reopen, or for a run the command line holds,
/// there are no events: the Board then shows only what the state holds, never a guessed step. Pure; the Board owns one.
/// </summary>
public sealed class LiveWork(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<(string Spec, string Task), LiveSession> _sessions = [];

    /// <summary>The task's live session; null when no event was seen for it.</summary>
    public LiveSession? For(string specId, string taskId) => _sessions.GetValueOrDefault((specId, taskId));

    /// <summary>Takes one event; true when a session changed (the Board redraws the card).</summary>
    public bool Apply(DeliveryEvent delivery)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        switch (delivery)
        {
            case SessionStarted s:
                var role = s.Role == SessionRole.Reviewer ? WorkingRole.Reviewer : WorkingRole.Builder;
                _sessions[(s.SpecId, s.TaskId)] = new LiveSession(role, s.Attempt, s.At, [new LiveStep(StepKind.Other, null, s.At) { IsStart = true }])
                {
                    Model = s.Model, ModelName = s.ModelName, Effort = s.Effort, Tier = s.Tier, Skills = s.Skills,
                };
                return true;
            case SessionStep step when _sessions.TryGetValue((step.SpecId, step.TaskId), out var session)
                && session.Role == (step.Role == SessionRole.Reviewer ? WorkingRole.Reviewer : WorkingRole.Builder):
                return Set(step.SpecId, step.TaskId, session, session.With(new LiveStep(step.Kind, step.ProofIndex, step.At)));
            case ProofEntryStarted { TaskId: { } task } proof:
                // The app proves the work itself: a Testing session starts at its first entry (no event carries a time: now).
                var key = (proof.SpecId, task);
                var at = _time.GetUtcNow();
                var testing = _sessions.TryGetValue(key, out var current) && current.Role == WorkingRole.Testing
                    ? current
                    : new LiveSession(WorkingRole.Testing, 0, at, []);
                return Set(proof.SpecId, task, current, testing.With(new LiveStep(StepKind.RunProof, proof.Index, at)));
            case Integrated i:
                return _sessions.Remove((i.SpecId, i.TaskId));
            default:
                return false;
        }
    }

    /// <summary>Forgets every session (another project, or the session closed).</summary>
    public void Clear() => _sessions.Clear();

    private bool Set(string spec, string task, LiveSession? before, LiveSession after)
    {
        if (ReferenceEquals(before, after))
            return false;
        _sessions[(spec, task)] = after;
        return true;
    }
}

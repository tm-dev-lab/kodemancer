using System.Security.Cryptography;

namespace Kodemancer.Core.Permissions;

/// <summary>Human approval of commands (LTP-074..LTP-079). The UI resolves; the gate requests.</summary>
public interface IApprovalBroker
{
    /// <summary>
    /// Waits for the human until a decision, a Stop or a cancellation (both deny). There is no timeout by
    /// default (market audit Q3, Kodemancer override of LTP-076): an unanswered request is "Needs you".
    /// </summary>
    Task<ApprovalOutcome> RequestAsync(ApprovalRequest request, CancellationToken ct);

    /// <summary>LTP-075: resolves one pending request of <paramref name="projectId"/>.</summary>
    ResolveResult Resolve(string projectId, string requestId, ApprovalDecision decision);

    /// <summary>LTP-076: denies every pending request of the execution at once; returns how many.</summary>
    int StopExecution(string projectId, string executionId);

    /// <summary>LTP-078: a "run" grant for this exact grant key (LTP-073) in this project and run.</summary>
    bool HasRunGrant(string projectId, string runId, string grantKey);

    /// <summary>LTP-078: ending a run clears its grants; later "run" decisions apply as once.</summary>
    void EndRun(string projectId, string runId);

    IReadOnlyList<PendingApproval> Pending(string projectId);
}

/// <summary>
/// In-process broker. Ids are 128-bit CSPRNG values as 32 lowercase hex characters (LTP-075).
/// Kodemancer is an in-process app, so the web server's status codes and its 64-pending flood cap
/// (LTP-075, LTP-077) are gone; results stay typed. No I/O and no event publication happen while the
/// registry lock is held (LTP-076, LTP-079). A request marked <see cref="ApprovalRequest.OnceOnly"/>
/// (market audit Q7) gets no run grant and is never saved: any decision but Deny applies as once.
/// </summary>
public sealed class ApprovalBroker : IApprovalBroker
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<(string Project, string Run, string Key)> _grants = [];
    private readonly HashSet<(string Project, string Run)> _endedRuns = [];
    private readonly Queue<(string Project, string Run)> _endedOrder = new();
    private readonly Func<string, IPolicyStore?> _storeFor;
    private readonly IPermissionEventSink _events;

    /// <param name="storeFor">The settings store of a project, for "always" (LTP-079); null means none.</param>
    /// <param name="events">Event sink for the UI and log.</param>
    public ApprovalBroker(Func<string, IPolicyStore?> storeFor, IPermissionEventSink events)
    {
        ArgumentNullException.ThrowIfNull(storeFor);
        ArgumentNullException.ThrowIfNull(events);
        _storeFor = storeFor;
        _events = events;
    }

    /// <summary>
    /// Optional wait limit, off by default: null waits until a decision, Stop or cancellation (market
    /// audit Q3). When set, an expired request is denied as LTP-076 describes.
    /// </summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>LTP-076: how long an abandoned waiter honors a resolution already in progress before denying.</summary>
    public TimeSpan ResolveGrace { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Measures <see cref="Timeout"/> and <see cref="ResolveGrace"/> (M3-40: tests move a manual clock).</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>Ended runs remembered so late "run" decisions apply as once (LTP-078); oldest forgotten first.</summary>
    public const int MaxEndedRuns = 4096;

    /// <summary>Id source; replaceable to test the id-failure path (LTP-077).</summary>
    public Func<string?> NewId { get; init; } = () => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public static bool IsValidId(string? id) =>
        id is { Length: 32 } && id.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    public async Task<ApprovalOutcome> RequestAsync(ApprovalRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ctx = request.Context;
        var key = AlwaysCriteria.GrantKey(request.CommandText);
        var parts = request.Parts.Select(p => new PartEntry(p, PartAlways(p, ctx.Role, request.Windows))).ToList();
        var lineOnceOnly = request.OnceOnly || parts.Any(p => p.Part.OnceOnly);
        var always = request.OnceOnly ? AlwaysDeniedReason.AskOnly
            : parts.Count > 0 ? LineAlways(request.CommandText, parts, lineOnceOnly)
            : AlwaysCriteria.Check(request.CommandText, ctx.Role, request.Windows);
        var id = NewId();
        var entry = new Entry(request, key, always, id ?? string.Empty) { Parts = parts, LineOnceOnly = lineOnceOnly };
        lock (_gate)
        {
            if (!lineOnceOnly && _grants.Contains((ctx.ProjectId, ctx.RunId, key)))
            {
                return new(true, ApprovalDecision.Run);
            }
            // LTP-077: without a usable id, deny at once with no entry and no event.
            if (!IsValidId(id) || _pending.ContainsKey(id!))
            {
                return ApprovalOutcome.Denied("no approval id could be made");
            }
            _pending.Add(entry.Id, entry);
        }
        _events.Publish(new PermissionRequested(entry.View()));
        try
        {
            return Timeout is { } limit
                ? await entry.Done.Task.WaitAsync(limit, Clock, ct).ConfigureAwait(false)
                : await entry.Done.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return await AbandonAsync(entry, "approval timed out").ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return await AbandonAsync(entry, "approval cancelled").ConfigureAwait(false);
        }
        finally
        {
            // Drop guard (LTP-076): the entry never outlives its waiter.
            lock (_gate)
            {
                _pending.Remove(entry.Id);
            }
        }
    }

    public ResolveResult Resolve(string projectId, string requestId, ApprovalDecision decision)
    {
        Entry? entry;
        lock (_gate)
        {
            if (!IsValidId(requestId) || !_pending.TryGetValue(requestId, out entry)
                || entry.Request.Context.ProjectId != projectId || entry.Done.Task.IsCompleted)
            {
                return new(ResolveStatus.NotPending);
            }
            _pending.Remove(requestId);
        }
        var ctx = entry.Request.Context;
        var persisted = false;
        // Market audit Q7: a once-only request never becomes a run grant or a saved pattern.
        var applied = entry.Request.OnceOnly && decision != ApprovalDecision.Deny ? ApprovalDecision.Once : decision;
        var siblings = new List<Entry>();
        ApprovalOutcome? outcome = null;
        try
        {
            if (applied == ApprovalDecision.Always && entry.Parts.Count > 0)
            {
                // M1-18b: "always" is saved per eligible part, never for the whole line; the line itself runs as Run or Once.
                var eligible = entry.Parts.Where(p => p.Always == AlwaysDeniedReason.None).ToList();
                var saved = entry.Always == AlwaysDeniedReason.Secret ? 0 : eligible.Count(p => TryPersist(ctx, p.Part.Command));
                persisted = saved > 0;
                applied = saved == entry.Parts.Count ? ApprovalDecision.Always : ApprovalDecision.Run;
            }
            else if (applied == ApprovalDecision.Always)
            {
                // LTP-079: re-check the criteria, persist outside the lock, fall back as in LTP-078.
                persisted = entry.Always == AlwaysDeniedReason.None && TryPersist(ctx, entry.Request.CommandText);
                applied = persisted ? ApprovalDecision.Always : ApprovalDecision.Run;
            }
            if (applied == ApprovalDecision.Run)
            {
                lock (_gate)
                {
                    // M1-18b: a line with a once-only part never gets a run grant.
                    if (_endedRuns.Contains((projectId, ctx.RunId)) || entry.Always == AlwaysDeniedReason.Secret || entry.LineOnceOnly)
                    {
                        applied = ApprovalDecision.Once;
                    }
                    else
                    {
                        _grants.Add((projectId, ctx.RunId, entry.Key));
                        // LTP-078: identical requests pending in the same run get the same decision.
                        siblings = _pending.Values
                            .Where(e => e.Request.Context.ProjectId == projectId && e.Request.Context.RunId == ctx.RunId && e.Key == entry.Key && !e.LineOnceOnly)
                            .ToList();
                        siblings.ForEach(e => _pending.Remove(e.Id));
                    }
                }
            }
            outcome = applied == ApprovalDecision.Deny
                ? ApprovalOutcome.Denied(ApprovalOutcome.DeniedMessage)
                : new ApprovalOutcome(true, applied, persisted);
            return new(ResolveStatus.Resolved, applied, persisted);
        }
        finally
        {
            // LTP-076: the entry taken from the registry is always completed, so its waiter never hangs.
            Complete(entry, outcome ?? ApprovalOutcome.Denied("the approval could not be applied"));
            foreach (var sibling in siblings)
            {
                Complete(sibling, new ApprovalOutcome(true, ApprovalDecision.Run));
            }
        }
    }

    /// <summary>LTP-079: any failure of the store (including an exception) means <c>persisted: false</c>, reported once as a warning.</summary>
    private bool TryPersist(ApprovalContext ctx, string commandText)
    {
        try
        {
            return _storeFor(ctx.ProjectId) is { } store && store.TryAddAllowed(GlobPattern.NormalizeWhitespace(commandText));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _events.Publish(new PermissionSettingsWarning(ctx.ProjectId, ctx.RunId, $"the command could not be saved as always ({ex.GetType().Name}: {ex.Message})"));
            return false;
        }
    }

    public int StopExecution(string projectId, string executionId)
    {
        List<Entry> stopped;
        lock (_gate)
        {
            stopped = _pending.Values
                .Where(e => e.Request.Context.ProjectId == projectId && e.Request.Context.ExecutionId == executionId)
                .ToList();
            stopped.ForEach(e => _pending.Remove(e.Id));
        }
        foreach (var e in stopped)
        {
            Complete(e, ApprovalOutcome.Denied("execution stopped"));
        }
        return stopped.Count;
    }

    public bool HasRunGrant(string projectId, string runId, string grantKey)
    {
        lock (_gate)
        {
            return _grants.Contains((projectId, runId, grantKey));
        }
    }

    public void EndRun(string projectId, string runId)
    {
        lock (_gate)
        {
            _grants.RemoveWhere(g => g.Project == projectId && g.Run == runId);
            if (_endedRuns.Add((projectId, runId)))
            {
                _endedOrder.Enqueue((projectId, runId));
                while (_endedOrder.Count > MaxEndedRuns)
                {
                    _endedRuns.Remove(_endedOrder.Dequeue());
                }
            }
        }
    }

    public IReadOnlyList<PendingApproval> Pending(string projectId)
    {
        lock (_gate)
        {
            return _pending.Values
                .Where(e => e.Request.Context.ProjectId == projectId && !e.Done.Task.IsCompleted)
                .Select(e => e.View())
                .ToList();
        }
    }

    private async Task<ApprovalOutcome> AbandonAsync(Entry entry, string reason)
    {
        bool mine;
        lock (_gate)
        {
            mine = _pending.Remove(entry.Id);
        }
        var outcome = ApprovalOutcome.Denied(reason);
        if (mine)
        {
            Complete(entry, outcome);
            return outcome;
        }
        // A resolution (or Stop) already took the entry and completes it in a finally; honor it, but
        // never wait unbounded (LTP-076): past the grace period the request is denied.
        try
        {
            return await entry.Done.Task.WaitAsync(ResolveGrace, Clock).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Complete(entry, outcome);
            return await entry.Done.Task.ConfigureAwait(false);
        }
    }

    private void Complete(Entry entry, ApprovalOutcome outcome)
    {
        if (entry.Done.TrySetResult(outcome))
        {
            _events.Publish(new PermissionResolved(entry.Request.Context.ProjectId, entry.Id, outcome.Applied, outcome.Persisted, outcome.Reason));
        }
    }

    /// <summary>M1-18b: a part's "always" status: the gate's reason when not offered, else LTP-072 on its canonical command.</summary>
    private static AlwaysDeniedReason PartAlways(ApprovalPart part, AgentRole role, bool windows) =>
        part.OnceOnly ? AlwaysDeniedReason.AskOnly
        : !part.AlwaysCandidate ? part.NotAlways
        : AlwaysCriteria.Check(part.Command, role, windows);

    /// <summary>The line offers "always" when some part may be saved and the line carries no secret.</summary>
    private static AlwaysDeniedReason LineAlways(string text, List<PartEntry> parts, bool lineOnceOnly)
    {
        if (SecretRedactor.ContainsSecret(text))
        {
            return AlwaysDeniedReason.Secret;
        }
        if (parts.Any(p => p.Always == AlwaysDeniedReason.None))
        {
            return AlwaysDeniedReason.None;
        }
        return lineOnceOnly ? AlwaysDeniedReason.AskOnly : parts[0].Always;
    }

    private sealed record PartEntry(ApprovalPart Part, AlwaysDeniedReason Always);

    private sealed class Entry(ApprovalRequest request, string key, AlwaysDeniedReason always, string id)
    {
        public List<PartEntry> Parts { get; init; } = [];

        /// <summary>The request or one of its parts is once-only: no run grant for the line.</summary>
        public bool LineOnceOnly { get; init; }

        public ApprovalRequest Request { get; } = request;

        public string Key { get; } = key;

        public AlwaysDeniedReason Always { get; } = always;

        public string Id { get; } = id;

        public TaskCompletionSource<ApprovalOutcome> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public PendingApproval View() => new(
            Id, Request.Context.ProjectId, Request.Context.Role, SecretRedactor.ForEvent(Request.Context.TaskId),
            SecretRedactor.ForEvent(Request.CommandText), Always == AlwaysDeniedReason.None, AlwaysCriteria.Code(Always))
        {
            Reason = Request.Reason is null ? null : SecretRedactor.ForEvent(Request.Reason),
            OnceOnly = Request.OnceOnly || (LineOnceOnly && Always != AlwaysDeniedReason.None),
            IsFileWrite = Request.IsFileWrite,
            Parts = Parts.Select(p => new PendingPart(
                SecretRedactor.ForEvent(p.Part.Command), SecretRedactor.ForEvent(p.Part.Reason), p.Part.OnceOnly,
                p.Always == AlwaysDeniedReason.None, AlwaysCriteria.Code(p.Always), p.Part.IsFragment)).ToList(),
        };
    }
}

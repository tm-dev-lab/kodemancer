using Kodemancer.Core.Permissions;
using Kodemancer.Presentation.Session;

namespace Kodemancer.Presentation.Shell;

/// <summary>M3-10: a command waiting in the hosted run's broker, with when it was asked (the panel's "waiting 0:42").</summary>
/// <param name="SpecId">The feature the hosted run was building when it asked.</param>
public sealed record LiveApproval(PendingApproval Request, DateTimeOffset Since, string? SpecId);

/// <summary>
/// M3-10: the approvals of the run the app hosts. Each request is stamped with the shell's clock when its
/// <see cref="PermissionRequested"/> arrives on the UI thread (the broker keeps no time; LTP-077 views are redacted), and
/// forgotten when it is resolved or its session goes; one seen before its event is stamped when first seen. Answering goes
/// to the session's broker off the UI thread: "Always" writes the project's command settings (LTP-079), and the waiting
/// command goes on in the hosted run.
/// </summary>
public sealed partial class ProjectRuns
{
    private readonly Dictionary<string, DateTimeOffset> _asked = new(StringComparer.Ordinal);

    /// <summary>The live approvals changed (one asked, one answered, or the run that held them ended).</summary>
    public event Action? ApprovalsChanged;

    /// <summary>The commands the hosted run waits on now, oldest first; empty without a session.</summary>
    public IReadOnlyList<LiveApproval> Approvals
    {
        get
        {
            if (_session is not { } session)
                return [];
            // Review round 1: a request seen before its PermissionRequested arrived is stamped once, when first seen, so its
            // wait time and its place in the order stay put on every later read.
            var now = _services.Time.GetUtcNow();
            return session.PendingApprovals
                .Select(p => new LiveApproval(p, Stamp(p.RequestId, now), _seen?.SpecId))
                .OrderBy(a => a.Since).ThenBy(a => a.Request.RequestId, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>
    /// Answers a waiting command (LTP-075). Off the UI thread; the result says what the broker applied (an Always it could not
    /// save is applied as a run grant, LTP-078/079), or <see cref="ResolveStatus.NotPending"/> when it was answered already or
    /// the run stopped meanwhile.
    /// </summary>
    public Task<ResolveResult> ResolveAsync(PendingApproval request, ApprovalDecision decision)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_session is not { } session)
            return Task.FromResult(new ResolveResult(ResolveStatus.NotPending));
        return Task.Run(() => session.Resolve(request, decision));
    }

    private DateTimeOffset Stamp(string requestId, DateTimeOffset now)
    {
        if (!_asked.TryGetValue(requestId, out var at))
            _asked[requestId] = at = now;
        return at;
    }

    private void OnPermission(ProjectSession session, PermissionEvent e)
    {
        if (!ReferenceEquals(session, _session))
            return;
        switch (e)
        {
            case PermissionRequested requested:
                Stamp(requested.Request.RequestId, _services.Time.GetUtcNow());
                break;
            case PermissionResolved resolved:
                _asked.Remove(resolved.RequestId);
                break;
        }
        Refresh();
        ApprovalsChanged?.Invoke();
    }
}

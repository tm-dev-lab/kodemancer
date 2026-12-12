using System.Collections.Concurrent;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Hosting;

/// <summary>
/// M3-22b: one session log per task per delivery run, under <c>.kodemancer/logs/&lt;spec&gt;/&lt;task&gt;/</c>, shared by the
/// runner (setup and proof lines, questions and answers, blocks: <see cref="ITaskLog"/>) and the task's executor and reviewer
/// sessions (tool calls, model calls), so the file reads in the order things happened. The file is made on the first line;
/// nothing stays open between lines (<see cref="SessionLog"/>), so the log needs no owner to close it.
/// </summary>
public sealed class TaskLogs(DeliveryPaths paths) : ITaskLog
{
    private readonly ConcurrentDictionary<(string Spec, string Task), Lazy<SessionLog>> _logs = new();

    /// <summary>The task's log in this run (created once; <see cref="SessionLog.Disabled"/> without the git-ignore file).</summary>
    public SessionLog For(string spec, string task) =>
        _logs.GetOrAdd((spec, task), key => new Lazy<SessionLog>(() => SessionLogs.For(paths, key.Spec, key.Task))).Value;

    public void Write(TaskLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        For(entry.SpecId, entry.TaskId).Write(entry.Type, [.. entry.Fields]);
    }
}

/// <summary>
/// M3-22b: the permission events of a task's session go to its log as well (a request, how it was resolved and why, an
/// automatic approval), then on to the host's sink unchanged. Texts are redacted by the log (LTP-077).
/// </summary>
public sealed class LoggedPermissionSink(IPermissionEventSink inner, SessionLog log) : IPermissionEventSink
{
    public void Publish(PermissionEvent permissionEvent)
    {
        ArgumentNullException.ThrowIfNull(permissionEvent);
        switch (permissionEvent)
        {
            case PermissionRequested r:
                log.Write("permission_requested", ("id", r.Request.RequestId), ("command", r.Request.Command), ("reason", r.Request.Reason),
                    ("always_denied_reason", r.Request.AlwaysDeniedReason));
                break;
            case PermissionResolved r:
                log.Write("permission_resolved", ("id", r.RequestId), ("applied", r.Applied.ToString()), ("persisted", r.Persisted), ("reason", r.Reason));
                break;
            case CommandAutoApproved a:
                log.Write("permission_auto_approved", ("code", a.Code), ("command", a.Command));
                break;
            case CommandJudgeRefused j:
                log.Write("permission_judge_refused", ("command", j.Command), ("reason", j.Reason));
                break;
            default:
                log.Write("permission_event", ("event", permissionEvent.GetType().Name));
                break;
        }
        inner.Publish(permissionEvent);
    }
}

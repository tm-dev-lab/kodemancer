using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Setup;
using DTS = Kodemancer.Core.Delivery.DeliveryTaskStatus;

namespace Kodemancer.Core.Delivery.Events;

/// <summary>
/// M3-22b: the task-log lines one durable state write implies, from the task before and after it, as <see cref="StateEvents"/>
/// does for the Board. Raising them from the save covers every writer that goes through it (the runner, a person's answer
/// through unblock) and needs no file writes in the runner. Per task, in the order things happened within one write: the
/// decisions taken alone (denials, the careful answer, a rewrite with the environment facts it saw), the setup result, the
/// attempt, the question that stopped the session and who answers it, the wait or block with its code, then the status.
/// Nothing for the first sight of a state or for a task it does not know yet.
/// </summary>
internal static class TaskLogDiff
{
    public static IReadOnlyList<TaskLogEntry> Entries(SpecState? before, SpecState after)
    {
        if (before is null)
            return [];
        var entries = new List<TaskLogEntry>();
        foreach (var t in after.Tasks)
        {
            if (before.Tasks.FirstOrDefault(o => o.TaskId == t.TaskId) is not { } old)
                continue;
            var log = new Lines(after.SpecId, t.TaskId, entries);
            foreach (var d in t.DecidedAlone.Skip(old.DecidedAlone.Count))
                Decision(log, t, d);
            if (t.LastSetup is { } setup && !Equals(setup, old.LastSetup))
                log.Add(TaskLogTypes.SetupResult, ("status", Code(setup.Status)), ("command", setup.Command), ("exit_code", setup.ExitCode),
                    ("detail", setup.Detail));
            if (t.AttemptLog.Count > old.AttemptLog.Count && t.AttemptLog[^1] is { } a)
                log.Add(TaskLogTypes.AttemptStarted, ("attempt", a.Number), ("tier", Code(a.Tier)), ("model", a.Model));
            Waits(log, old, t);
            if (old.Status != t.Status)
                log.Add(TaskLogTypes.StatusChanged, ("from", Code(old.Status)), ("to", Code(t.Status)),
                    ("note", t.Note != old.Note && !string.IsNullOrWhiteSpace(t.Note) ? LogTail.Of(t.Note, 20, 2048) : null));
        }
        return entries;
    }

    private static void Decision(Lines log, TaskState t, AloneDecision d)
    {
        var detail = (int i) => d.Details.Count > i ? d.Details[i] : null;
        switch (d.Kind)
        {
            case DecisionKind.CommandDenied:
                log.Add(TaskLogTypes.CommandDenied, ("command", detail(0)), ("reason_code", d.Reason), ("why", detail(1)));
                break;
            case DecisionKind.QuestionAnswered:
                log.Add(TaskLogTypes.Question, ("question", detail(0)), ("answered_by", TaskLogCodes.ByApp), ("reason_code", d.Reason),
                    ("answer", d.Details.Skip(1).FirstOrDefault(x => x.StartsWith("chosen: ", StringComparison.Ordinal))?["chosen: ".Length..]),
                    ("not_taken", d.Details.Where(x => x.StartsWith("not taken: ", StringComparison.Ordinal)).Select(x => x["not taken: ".Length..]).ToList()));
                break;
            case DecisionKind.TaskRewritten:
                // M3-22a (4): the facts the rewrite saw (denials, the setup result), so the log says why it was rewritten so.
                log.Add(TaskLogTypes.TaskRewritten, ("block_code", d.Reason), ("details", d.Details), ("environment_facts", RewriteRequest.FactsOf(t)));
                break;
            default:
                log.Add(TaskLogTypes.DecidedAlone, ("kind", Code(d.Kind)), ("reason_code", d.Reason), ("details", d.Details));
                break;
        }
    }

    /// <summary>A new wait or block, the question behind it and who answers it; a person's answer to a question.</summary>
    private static void Waits(Lines log, TaskState old, TaskState t)
    {
        var asked = t.LastResult?.Question;
        if (t.NeedsYou.Count > old.NeedsYou.Count && t.NeedsYou[^1] is { } wait)
        {
            if (wait.Kind == NeedsYouKind.Question && asked is not null)
                log.Add(TaskLogTypes.Question, ("question", asked.Text), ("options", asked.Options), ("answered_by", TaskLogCodes.ByNone),
                    ("reason_code", TaskLogCodes.WaitingForPerson));
            var i = wait.Detail.IndexOf(": ", StringComparison.Ordinal);
            log.Add(TaskLogTypes.NeedsYou, ("kind", Code(wait.Kind)), ("code", i > 0 ? wait.Detail[..i] : "needs_you"), ("detail", LogTail.Of(wait.Detail)));
        }
        if (t is { Status: DTS.Blocked, Block: { } block }
            && (old.Status != DTS.Blocked || old.Block is not { } was || was.Code != block.Code || was.Detail != block.Detail))
        {
            if (block.Code == SetupCodes.CommandNeeded && asked is not null) // M3-22a (3): the question no one answers, and why
                log.Add(TaskLogTypes.Question, ("question", asked.Text), ("options", asked.Options), ("answered_by", TaskLogCodes.ByNone),
                    ("reason_code", SetupCodes.CommandNeeded));
            log.Add(TaskLogTypes.Blocked, ("code", block.Code), ("class", Code(block.Class)), ("detail", LogTail.Of(block.Detail)),
                ("options", block.Options.Select(o => o.Id).ToList()));
        }
        if (old is { Status: DTS.NeedsYou, NeedsYou: [.., { Kind: NeedsYouKind.Question }] } && t.Status != DTS.NeedsYou
            && !string.IsNullOrWhiteSpace(t.Note) && t.Note != old.Note)
            log.Add(TaskLogTypes.Question, ("question", old.LastResult?.Question?.Text), ("answered_by", TaskLogCodes.ByPerson),
                ("answer", LogTail.Of(t.Note, 20, 2048)));
    }

    private static string Code<T>(T value)
        where T : struct, Enum => DeliveryEventCodes.Of(value);

    private readonly struct Lines(string spec, string task, List<TaskLogEntry> into)
    {
        public void Add(string type, params (string Name, object? Value)[] fields) => into.Add(new TaskLogEntry(spec, task, type, fields));
    }
}

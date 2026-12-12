using System.Diagnostics;

namespace Kodemancer.Core.Delivery.Events;

/// <summary>
/// M3-22b: the task's session log as the runner sees it (setup and proof lines with their output, questions and the answers
/// taken, denials, blocks and rewrites), so a person opening the log can see why a task stopped. Unlike
/// <see cref="IDeliveryEvents"/> (codes only, for the Board), an entry carries text: every text is redacted before it is cut
/// (<see cref="Agents.LogTail"/>), and the host's writer redacts again when it writes (LTP-077, DLV-048). A writer must not
/// block or throw; the runner guards it (<see cref="TaskLogGuard"/>).
/// </summary>
public interface ITaskLog
{
    void Write(TaskLogEntry entry);
}

/// <summary>The default: no log.</summary>
public sealed class NoTaskLog : ITaskLog
{
    public static readonly NoTaskLog Instance = new();

    public void Write(TaskLogEntry entry)
    {
    }
}

/// <summary>One line of a task's log: its type and fields (values: string, bool, int, long, null, or string lists).</summary>
public sealed record TaskLogEntry(string SpecId, string TaskId, string Type, IReadOnlyList<(string Name, object? Value)> Fields)
{
    public object? this[string name] => Fields.FirstOrDefault(f => f.Name == name).Value;
}

/// <summary>Stable line types of the runner's part of a task log.</summary>
public static class TaskLogTypes
{
    /// <summary>One setup or proof line that ran: the line, exit code, duration and output tail.</summary>
    public const string CommandRun = "command_run";

    /// <summary>How a setup or proof run ended as a whole (status, problem code), or why it could not run.</summary>
    public const string RunResult = "run_result";

    /// <summary>The setup did not run, and why (<see cref="TaskLogCodes"/>).</summary>
    public const string SetupSkipped = "setup_skipped";

    public const string SetupResult = "setup_result";
    public const string AttemptStarted = "attempt_started";
    public const string StatusChanged = "task_status";

    /// <summary>The agent's question and the answer taken: who answered (person, app, none) and why.</summary>
    public const string Question = "question";

    public const string CommandDenied = "command_denied";
    public const string DecidedAlone = "decided_alone";
    public const string TaskRewritten = "task_rewritten";
    public const string Blocked = "blocked";
    public const string NeedsYou = "needs_you";

    /// <summary>How the run left the task: its end, code and detail (also a stop that changed no state).</summary>
    public const string RunEnd = "run_end";

    /// <summary>The planner's rewrite of a stuck task was refused or failed; the task stays blocked.</summary>
    public const string RewriteRefused = "rewrite_refused";
}

/// <summary>Stable codes of the task log.</summary>
public static class TaskLogCodes
{
    /// <summary>The setup's input files do not exist yet (the task creates the manifest).</summary>
    public const string InputsMissing = "inputs_missing";

    /// <summary>The setup already ran for these input files in this run.</summary>
    public const string InputsUnchanged = "inputs_unchanged";

    /// <summary>Who answered a question.</summary>
    public const string ByPerson = "person";

    public const string ByApp = "app";
    public const string ByNone = "none";

    /// <summary>A question with no answer yet: it waits for the person.</summary>
    public const string WaitingForPerson = "waiting_for_person";

    public const string Setup = "setup";
    public const string Proof = "proof";
}

/// <summary>
/// The runner's guard around the host's writer: a writer that throws never breaks the run. The failure is traced once and the
/// log is turned off for the rest of the run (never swallowed silently).
/// </summary>
internal sealed class TaskLogGuard(ITaskLog? inner) : ITaskLog
{
    private readonly ITaskLog _inner = inner ?? NoTaskLog.Instance;
    private volatile bool _failed;

    public bool Enabled => !_failed && _inner is not NoTaskLog;

    public void Write(TaskLogEntry entry)
    {
        if (!Enabled)
            return;
        try
        {
            _inner.Write(entry);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _failed = true;
            Trace.TraceWarning($"task log stopped: {ex.GetType().Name}: {Agents.LogTail.Summary(ex.Message)}");
        }
    }

    public void Write(IEnumerable<TaskLogEntry> entries)
    {
        foreach (var e in entries)
            Write(e);
    }
}

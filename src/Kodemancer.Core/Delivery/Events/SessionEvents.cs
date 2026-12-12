using Kodemancer.Core.Agents;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Events;

/// <summary>M3-22j: the session working on a task: the one that writes the code, or the one that judges it.</summary>
public enum SessionRole
{
    Builder,
    Reviewer,
}

/// <summary>
/// M3-22j (gap5/BoardWhoIsWorking): a builder or reviewer session of a task starts, with what it runs on: the try, the model
/// tier, the model id and its catalog display name, the effort it was bound with and the names of the skills it was given
/// ("Extra know-how"). Raised for every session (a resumed attempt and a new session after failed tests included), just
/// before the session runs. Ids, codes and names only: never a prompt, a key or a service address.
/// </summary>
public sealed record SessionStarted(string SpecId, string TaskId, SessionRole Role, int Attempt, DateTimeOffset At) : DeliveryEvent(SpecId)
{
    public Tier? Tier { get; init; }

    /// <summary>The model id; null when the binding is not known.</summary>
    public string? Model { get; init; }

    /// <summary>The catalog's display name of <see cref="Model"/>; null when the catalog does not list it (the id is shown).</summary>
    public string? ModelName { get; init; }

    /// <summary>The reasoning effort the model was bound with; null when none was set.</summary>
    public Effort? Effort { get; init; }

    /// <summary>The skills this session was given (its role's only), by name.</summary>
    public IReadOnlyList<string> Skills { get; init; } = [];
}

/// <summary>M3-22j: what a session's tool call does, as a code; the app says it in plain words.</summary>
public enum StepKind
{
    /// <summary>A tool with no plain words ("Working on the code").</summary>
    Other,

    /// <summary><c>read_file</c>, <c>list_dir</c>.</summary>
    Read,

    /// <summary><c>search</c>.</summary>
    Search,

    /// <summary>The reviewer's <c>diff_file</c>.</summary>
    ReadChanges,

    /// <summary><c>write_file</c>, <c>str_replace</c>, <c>apply_patch</c>.</summary>
    Change,

    /// <summary><c>run_command</c> with one of the task's proof lines (<see cref="SessionStep.ProofIndex"/>).</summary>
    RunProof,

    /// <summary><c>run_command</c> with any other command.</summary>
    RunCommand,

    /// <summary><c>submit_result</c>: the builder hands the work over.</summary>
    Submit,

    /// <summary><c>request_host_setup</c>.</summary>
    AskSetup,
}

/// <summary>
/// M3-22j: a session's tool call starts (the Board's current step). Codes only: the command and every other argument stay in the
/// session (the log has them, redacted). Not a state change: a listener must not reload anything for it.
/// </summary>
public sealed record SessionStep(string SpecId, string TaskId, SessionRole Role, StepKind Kind, DateTimeOffset At) : DeliveryEvent(SpecId)
{
    /// <summary>For <see cref="StepKind.RunProof"/>: which of the task's proof lines runs (from 0).</summary>
    public int? ProofIndex { get; init; }
}

/// <summary>M3-22j: a tool call to a <see cref="StepKind"/>. Pure.</summary>
public static class SessionSteps
{
    /// <param name="command">The redacted command of a <c>run_command</c> call (<see cref="LoopEvent.ToolStarted.Command"/>).</param>
    /// <param name="proof">The task's proof lines; a command equal to one (spaces trimmed, redacted alike) is the proof.</param>
    public static (StepKind Kind, int? ProofIndex) Classify(string tool, string? command, IReadOnlyList<string> proof)
    {
        ArgumentNullException.ThrowIfNull(proof);
        switch (tool)
        {
            case "read_file" or "list_dir":
                return (StepKind.Read, null);
            case "search":
                return (StepKind.Search, null);
            case "diff_file":
                return (StepKind.ReadChanges, null);
            case "write_file" or "str_replace" or "apply_patch":
                return (StepKind.Change, null);
            case "submit_result":
                return (StepKind.Submit, null);
            case "request_host_setup":
                return (StepKind.AskSetup, null);
            case "run_command":
                var line = command?.Trim();
                for (var i = 0; line is { Length: > 0 } && i < proof.Count; i++)
                {
                    if (string.Equals(LogTail.Redacted(proof[i]).Trim(), line, StringComparison.Ordinal))
                        return (StepKind.RunProof, i);
                }
                return (StepKind.RunCommand, null);
            default:
                return (StepKind.Other, null);
        }
    }
}

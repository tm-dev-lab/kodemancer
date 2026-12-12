using System.Globalization;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Planner;

public enum PlannerPhase
{
    Planning,
    AwaitingAnswers,

    /// <summary>The plan on disk passed the checks; a resume re-checks it without a model call.</summary>
    Checked,
}

/// <summary>
/// RPL-036: the planner's progress, saved after every turn to <c>.kodemancer/state/&lt;spec&gt;.planner.json</c> so an
/// interrupted planning resumes from it and the files on disk, never from chat history. The request and answer notes
/// are stored redacted (DLV-048).
/// </summary>
public sealed record PlannerState(
    int Version,
    string SpecId,
    string Request,
    PlannerPhase Phase,
    IReadOnlyList<PlanQuestion> Questions,
    IReadOnlyList<PlanAnswer> Answers,
    int Turns)
{
    public const int CurrentVersion = 1;

    /// <summary>
    /// M3-14 "Ask for changes": the changes the human asked for after a plan was written, oldest first, stored redacted
    /// (DLV-048). Rendered in the snapshot so the next turn rewrites the plan; a file written before M3-14 loads with none.
    /// </summary>
    public IReadOnlyList<string> Changes { get; init; } = [];

    public static PlannerState Start(string specId, string request) => new(CurrentVersion, specId, request, PlannerPhase.Planning, [], [], 0);
}

/// <summary>Compare-before-write store of <see cref="PlannerState"/> (DLV-005/006), like <see cref="StateStore"/>.</summary>
public sealed class PlannerStore(DeliveryPaths paths, string specId)
{
    private string? _hash;

    private string File => paths.PlannerFile(specId);

    public Result<PlannerState?, DeliveryError> Load()
    {
        var read = AtomicFile.Read(File);
        if (!read.TryGetValue(out var file))
            return read.Error;
        if (!file.Exists)
            return Result.Ok<PlannerState?, DeliveryError>(null);
        var state = DeliveryJson.Deserialize<PlannerState>(file.Bytes);
        if (!state.TryGetValue(out var value))
            return state.Error;
        if (value.Version != PlannerState.CurrentVersion || value.SpecId != specId || value.Questions is null || value.Answers is null
            || (value.Answers.Count > 0 && PlanQuestions.Validate(value.Questions, value.Answers) is not null))
            return new DeliveryError(DeliveryCodes.InvalidState, $"planner state of `{specId}` is not usable (version {value.Version})");
        _hash = file.Hash;
        return value;
    }

    public DeliveryError? Save(PlannerState state)
    {
        var written = AtomicFile.Write(File, DeliveryJson.Serialize(state), _hash);
        if (!written.TryGetValue(out var hash))
            return written.Error;
        _hash = hash;
        return null;
    }
}

/// <summary>RPL-036: the app's view of the project for the planner's opening message. Pure apart from reading the repo.</summary>
public static class PlannerSnapshot
{
    /// <param name="checkErrors">The current draft's plan check errors, so a new call knows what still fails (RPL-030).</param>
    public static string Render(string repoRoot, PlannerState state, IReadOnlyList<Plan.PlanIssue> checkErrors)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(checkErrors);
        var paths = new DeliveryPaths(repoRoot);
        var specsDir = Path.Combine(paths.Root, "specs");
        var folders = Directory.Exists(specsDir) ? Directory.EnumerateDirectories(specsDir).Select(Path.GetFileName).OfType<string>() : [];
        var states = Directory.Exists(paths.StateDir) ? Directory.EnumerateFiles(paths.StateDir, "*.json").Select(Path.GetFileNameWithoutExtension).OfType<string>() : [];
        var specs = folders.Concat(states).Where(DeliveryIds.IsValid).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(id => $"{id} ({SpecStatusOf(paths, id)})").ToList();
        var tasksDir = paths.TasksDir(state.SpecId);
        var tasks = Directory.Exists(tasksDir)
            ? Directory.EnumerateFiles(tasksDir, "*.md").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal).ToList()
            : [];
        var readme = Directory.EnumerateFiles(Path.GetFullPath(repoRoot))
            .Any(f => Path.GetFileName(f).StartsWith("README", StringComparison.OrdinalIgnoreCase));
        var b = new StringBuilder("## State snapshot (from the app)\n");
        b.Append("- Spec id to plan: ").Append(state.SpecId).Append('\n');
        b.Append("- Specs in this repository: ").Append(specs.Count == 0 ? "none" : string.Join(", ", specs)).Append('\n');
        b.Append("- Draft of this spec: spec.md ").Append(File.Exists(paths.SpecFile(state.SpecId)) ? "written" : "not written")
            .Append("; tasks: ").Append(tasks.Count == 0 ? "none" : string.Join(", ", tasks)).Append('\n');
        b.Append("- README at the repository root: ").Append(readme ? "yes" : "no").Append('\n');
        b.Append("- Planning turns so far: ").Append(state.Turns).Append('\n');
        b.Append("- Questions: ").Append(state.Questions.Count == 0 ? "none asked" : $"{state.Questions.Count} asked, answered below").Append('\n');
        if (checkErrors.Count > 0)
            b.Append("- The draft fails the app's plan check:\n").AppendJoin("", checkErrors.Select(e => $"  - {e.Code}: {e.Detail}\n"));
        b.Append(Intake.ProfileBrief.Render(repoRoot)); // M3-23: the profile, for every feature, with its stale flag
        b.Append(Skills.ProjectSkills.Brief(repoRoot)); // M3-22k: the project's skills to reuse or improve (bounded)
        b.Append("\n## Request\n").Append(state.Request).Append('\n');
        if (state.Answers.Count > 0)
        {
            b.Append("\n## Answers\n");
            foreach (var q in state.Questions)
            {
                // M3-22d: an own answer goes as the person's words, none of the options; an unknown answer is said, never thrown.
                var a = state.Answers.FirstOrDefault(x => x.QuestionId == q.Id);
                var option = a is null ? null : q.Options.FirstOrDefault(o => o.Id == a.OptionId);
                if (a is { IsOwn: true })
                    b.Append(CultureInfo.InvariantCulture, $"- {q.Text} -> none of the options; the user's own answer: {a.Own!.ReplaceLineEndings(" ")}\n");
                else if (a is null || option is null)
                    b.Append(CultureInfo.InvariantCulture, $"- {q.Text} -> not answered\n");
                else
                    b.Append(CultureInfo.InvariantCulture, $"- {q.Text} -> {option.Text}{(a.OptionId == q.Recommended ? " (recommended)" : "")}{(a.Note is null ? "" : $"; note: {a.Note}")}\n");
            }
        }
        if (state.Changes.Count > 0)
        {
            // M3-14: what the human asked to change in the written plan; the plan is rewritten with write_plan.
            b.Append("\n## Changes the user asked for (oldest first; rewrite the plan with write_plan to apply them)\n");
            foreach (var change in state.Changes)
                b.Append("- ").Append(change.ReplaceLineEndings(" ")).Append('\n');
        }
        return b.ToString();
    }

    /// <summary>Delivery state is authoritative (RPL-036); the draft's front matter only when there is none.</summary>
    private static string SpecStatusOf(DeliveryPaths paths, string id)
    {
        var state = new StateStore(paths).Load(id);
        if (!state.IsSuccess)
            return "unreadable state";
        if (state.Value.State is { } delivery)
            return Name(delivery.Status);
        var read = AtomicFile.Read(paths.SpecFile(id));
        if (!read.TryGetValue(out var file) || !file.Exists)
            return "no spec.md";
        var spec = SpecDocument.Parse(Encoding.UTF8.GetString(file.Bytes));
        return spec.TryGetValue(out var doc) ? Name(doc.Status) : "unreadable spec.md";
    }

    private static string Name(SpecStatus status) => JsonNamingPolicy.SnakeCaseUpper.ConvertName(status.ToString());
}

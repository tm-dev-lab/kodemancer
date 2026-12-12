using System.Text.Json;
using System.Text.Json.Serialization;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.TryIt;

/// <summary>M3-22i (gap5): what the person can do with the finished work.</summary>
public enum TryItKind
{
    /// <summary>Something to run: numbered steps, what to look at.</summary>
    Run,

    /// <summary>A part to use in code: where it is, one usage line, the command that runs its tests.</summary>
    Library,

    /// <summary>Nothing to run (an internal change), and why; the proof command.</summary>
    None,
}

/// <summary>One step: the planner's plain title ("Start the shop"), the exact command and an optional note under it.</summary>
public sealed record TryItStep(string Label, string Command, string? Note = null);

/// <summary>"What to look at": the planner's sentence and an address it names (kept only when the project has it).</summary>
public sealed record TryItLookAt(string Text, string? Address = null);

/// <summary>"An example request": the planner's sentence and the request command (kept only when the project's docs have it).</summary>
public sealed record TryItRequest(string Text, string Command);

/// <summary>"Where it is": the file, the symbol in it, and the planner's sentence about it.</summary>
public sealed record TryItWhere(string Path, string Symbol, string Text);

/// <summary>Where the steps come from: a project file and, optionally, its section ("README.md › Running the shop").</summary>
public sealed record TryItSource(string File, string? Section = null);

/// <summary>
/// M3-22i (gap5 PlanTryIt, FinalReportTryIt): the planner's "How to try it", approved with the plan inside <c>spec.md</c>
/// (section <see cref="SectionTitle"/>, written by the app from <c>write_plan</c>'s <c>try_it</c>), and, after the final check,
/// the same shape as confirmed on the finished work (<see cref="FinalVerificationState.TryIt"/>). <see cref="Summary"/> is the
/// planner's one line the plan pane shows. The texts are the planner's words; the commands are checked by the final check.
/// </summary>
public sealed record TryItPlan(TryItKind Kind, string Summary)
{
    public const string SectionTitle = "How to try it";

    public IReadOnlyList<TryItStep> Steps { get; init; } = [];

    public TryItLookAt? LookAt { get; init; }

    public TryItRequest? Request { get; init; }

    public TryItWhere? Where { get; init; }

    /// <summary>The usage line of a part to use in code (code, copyable).</summary>
    public string? Usage { get; init; }

    /// <summary>"an internal change in {area}" (kind none).</summary>
    public string? Area { get; init; }

    /// <summary>Why there is nothing to run (kind none), one sentence.</summary>
    public string? WhyNothing { get; init; }

    /// <summary>The command that proves it (kind library: "Run its tests"; kind none: "The proof").</summary>
    public string? ProofCommand { get; init; }

    public TryItSource? Source { get; init; }

    /// <summary>The JSON shape of the spec section and of <c>write_plan</c>'s <c>try_it</c>: snake_case, lower-case kinds.</summary>
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) },
    };

    /// <summary>
    /// The section the app appends to <c>spec.md</c>: the planner's summary (readable as it is), then the whole field as a
    /// fenced JSON block, which <see cref="FromSection"/> reads back.
    /// </summary>
    public string RenderSection()
    {
        var steps = Steps.Count == 0 ? null : Steps;
        var shape = new Shape(Kind, Summary, steps, LookAt, Request, Where, Usage, Area, WhyNothing, ProofCommand, Source);
        return $"## {SectionTitle}\n{Summary}\n\n```json\n{JsonSerializer.Serialize(shape, Json).ReplaceLineEndings("\n")}\n```\n";
    }

    /// <summary>The section's text (as <see cref="MarkdownSections"/> splits it) back to the field; a bad block is a coded error.</summary>
    public static Result<TryItPlan, DeliveryError> FromSection(string section)
    {
        ArgumentNullException.ThrowIfNull(section);
        var lines = section.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var open = Array.FindIndex(lines, l => l.TrimStart().StartsWith("```", StringComparison.Ordinal));
        var close = open < 0 ? -1 : Array.FindIndex(lines, open + 1, l => l.TrimStart().StartsWith("```", StringComparison.Ordinal));
        if (close < 0)
            return new DeliveryError(TryItCodes.Invalid, $"section `## {SectionTitle}` has no fenced JSON block");
        try
        {
            using var doc = JsonDocument.Parse(string.Join('\n', lines[(open + 1)..close]));
            var parsed = TryItFields.Parse(doc.RootElement);
            return parsed.TryGetValue(out var plan) ? plan : new DeliveryError(TryItCodes.Invalid, string.Join("; ", parsed.Error.Select(e => e.Detail)));
        }
        catch (JsonException ex)
        {
            return new DeliveryError(TryItCodes.Invalid, $"section `## {SectionTitle}`: {ex.Message}");
        }
    }

    private sealed record Shape(TryItKind Kind, string Summary, IReadOnlyList<TryItStep>? Steps, TryItLookAt? LookAt, TryItRequest? Request,
        TryItWhere? Where, string? Usage, string? Area, string? WhyNothing, string? ProofCommand, TryItSource? Source);
}

/// <summary>Stable codes of the try-it field.</summary>
public static class TryItCodes
{
    /// <summary><c>write_plan</c> without <c>try_it</c> (a plan problem the planner is asked to fix).</summary>
    public const string Missing = "try_it_missing";

    /// <summary>A <c>try_it</c> that breaks a rule (shape, one line, a path outside the project).</summary>
    public const string Invalid = "try_it_invalid";

    /// <summary>
    /// A <c>try_it</c> path into the app's own folder (<c>.kodemancer/</c>: the spec, tasks and skills the planner wrote). Only the
    /// project's own files can confirm a command, never the plan's text (M3-22i review F-01).
    /// </summary>
    public const string AppFolder = "try_it_app_folder";

    /// <summary>A <c>source.file</c> that is not a written guide (Markdown or plain text).</summary>
    public const string NotAGuide = "try_it_not_a_guide";
}

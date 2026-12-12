using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Delivery.Planner;

public sealed record PlanOption(string Id, string Text);

/// <summary>RPL-033: one specific question with 2 to 4 options, the recommended option and why.</summary>
public sealed record PlanQuestion(string Id, string Text, IReadOnlyList<PlanOption> Options, string Recommended, string Why);

/// <summary>The human's choice for one question; <see cref="Note"/> is optional free text.</summary>
public sealed record PlanAnswer(string QuestionId, string OptionId, string? Note = null)
{
    /// <summary>
    /// M3-22d (owner, 2026-12-11): the person's own answer, written in place of an option ("Other: write your own answer"). When
    /// set, no option is chosen (<see cref="OptionId"/> is empty) and there is no note. A typed field, never a reserved option id:
    /// option ids are the model's, so any sentinel could collide with one.
    /// </summary>
    public string? Own { get; init; }

    public bool IsOwn => !string.IsNullOrWhiteSpace(Own);

    /// <summary>M3-22d: an answer in the person's own words.</summary>
    public static PlanAnswer Written(string questionId, string text) => new(questionId, string.Empty) { Own = text.Trim() };
}

/// <summary>RPL-033 questions as typed data: parsed from the model, answered by the human or by <c>--decide</c>.</summary>
public static class PlanQuestions
{
    public const int MaxQuestions = 4;
    public const int MinOptions = 2;
    public const int MaxOptions = 4;

    public static Result<IReadOnlyList<PlanQuestion>, IReadOnlyList<DeliveryError>> Parse(JsonElement args)
    {
        var errors = new List<DeliveryError>();
        void Bad(string detail) => errors.Add(new(PlannerCodes.QuestionInvalid, detail));
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("questions", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return Result.Fail<IReadOnlyList<PlanQuestion>, IReadOnlyList<DeliveryError>>([new(PlannerCodes.QuestionInvalid, "`questions` must be an array")]);
        }
        var count = list.GetArrayLength();
        if (count is 0 or > MaxQuestions)
            Bad($"ask 1 to {MaxQuestions} questions, not {count} (RPL-033)");
        var questions = new List<PlanQuestion>();
        foreach (var q in list.EnumerateArray())
        {
            var id = Str(q, "id");
            var options = q.ValueKind == JsonValueKind.Object && q.TryGetProperty("options", out var o) && o.ValueKind == JsonValueKind.Array
                ? o.EnumerateArray().Select(x => new PlanOption(Str(x, "id") ?? "", Str(x, "text") ?? "")).ToList()
                : [];
            var (text, recommended, why) = (Str(q, "text"), Str(q, "recommended"), Str(q, "why"));
            if (id is null || text is null || recommended is null || why is null)
            {
                Bad("every question needs id, text, options, recommended and why");
                continue;
            }
            if (options.Count is < MinOptions or > MaxOptions || options.Any(x => x.Id.Length == 0 || x.Text.Length == 0))
                Bad($"question {id} needs {MinOptions} to {MaxOptions} options, each with id and text");
            else if (options.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != options.Count)
                Bad($"question {id} repeats an option id");
            else if (options.All(x => x.Id != recommended))
                Bad($"question {id} recommends `{recommended}`, which is not one of its options");
            questions.Add(new(id, text, options, recommended, why));
        }
        if (questions.Select(q => q.Id).Distinct(StringComparer.Ordinal).Count() != questions.Count)
            Bad("question ids must be unique");
        return errors.Count == 0
            ? Result.Ok<IReadOnlyList<PlanQuestion>, IReadOnlyList<DeliveryError>>(questions)
            : Result.Fail<IReadOnlyList<PlanQuestion>, IReadOnlyList<DeliveryError>>(errors);
    }

    /// <summary><c>--decide</c>: every recommended option (RPL-033 "Decide for me").</summary>
    public static IReadOnlyList<PlanAnswer> Decide(IReadOnlyList<PlanQuestion> questions) =>
        questions.Select(q => new PlanAnswer(q.Id, q.Recommended)).ToList();

    /// <summary>Every question answered exactly once with one of its options; nothing else.</summary>
    public static DeliveryError? Validate(IReadOnlyList<PlanQuestion> questions, IReadOnlyList<PlanAnswer> answers)
    {
        ArgumentNullException.ThrowIfNull(questions);
        ArgumentNullException.ThrowIfNull(answers);
        foreach (var q in questions)
        {
            var mine = answers.Where(a => a.QuestionId == q.Id).ToList();
            if (mine.Count != 1)
                return new(PlannerCodes.AnswerInvalid, $"question {q.Id} needs exactly one answer, got {mine.Count}");
            if (mine[0].Own is not null)
            {
                // M3-22d: an own answer is text, with no option and no note beside it.
                if (!mine[0].IsOwn || mine[0].OptionId.Length > 0 || mine[0].Note is not null)
                    return new(PlannerCodes.AnswerInvalid, $"question {q.Id}: an own answer needs text, and no option or note");
                continue;
            }
            if (q.Options.All(o => o.Id != mine[0].OptionId))
                return new(PlannerCodes.AnswerInvalid, $"`{mine[0].OptionId}` is not an option of question {q.Id}");
        }
        return answers.FirstOrDefault(a => questions.All(q => q.Id != a.QuestionId)) is { } stray
            ? new(PlannerCodes.AnswerInvalid, $"there is no question {stray.QuestionId}")
            : null;
    }

    private static string? Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s
            ? s.Trim()
            : null;
}

/// <summary>
/// <c>ask_questions</c>: the planner's one round of questions (RPL-033), validated and kept in a slot. It changes nothing;
/// the session returns the questions as Needs you and the next session gets the answers. Offered only while the spec
/// has no questions yet, so a resume never grants a second round.
/// </summary>
public sealed class AskQuestionsTool : ITool
{
    public const string ToolName = "ask_questions";

    public string Name => ToolName;

    public bool IsReadOnly => true;

    public IReadOnlyList<PlanQuestion>? Latest { get; private set; }

    public ToolDefinition Definition { get; } = new(
        ToolName,
        "Ask the human, once and before writing the plan, about the open choices that would materially change what gets built "
        + "or be costly to reverse; never about what the repository or the request already settles. Then reply with one short line and no "
        + "tool calls; planning continues with the answers.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["questions"],"properties":{
          "questions":{"type":"array","minItems":1,"maxItems":4,"items":{"type":"object","additionalProperties":false,
            "required":["id","text","options","recommended","why"],"properties":{
              "id":{"type":"string"},"text":{"type":"string"},
              "options":{"type":"array","minItems":2,"maxItems":4,"items":{"type":"object",
                "additionalProperties":false,"required":["id","text"],"properties":{"id":{"type":"string"},"text":{"type":"string"}}}},
              "recommended":{"type":"string","description":"The id of the option you recommend."},
              "why":{"type":"string","description":"Why you recommend it, in one sentence."}}}}}}
        """));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var parsed = PlanQuestions.Parse(args);
        if (!parsed.TryGetValue(out var questions))
        {
            return Task.FromResult(ToolOutput.Error("questions not recorded:\n" + string.Join('\n', parsed.Error.Select(e => $"- {e.Code}: {e.Detail}"))));
        }
        Latest = questions;
        return Task.FromResult(ToolOutput.Ok("questions recorded. Reply with one short line and no tool calls; the human answers next."));
    }
}

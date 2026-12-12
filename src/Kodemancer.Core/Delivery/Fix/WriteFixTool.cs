using System.Text;
using System.Text.Json;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Delivery.Fix;

/// <summary>
/// M3-33 <c>write_fix</c>: the fix planner's only write. One call carries the whole proposed fix (title, plain-words explanation,
/// what was looked at, one to <see cref="MaxTasks"/> tasks as fields) and replaces the earlier proposal. The app gives the ids
/// (after every id the feature has) and makes each task depend on every task before it, so the fix builds on the finished work;
/// it then runs the plan check (M2-05) on the feature's tasks plus the new ones. Any problem refuses the whole call with coded
/// errors, and nothing is kept. Nothing is written to disk here: the session saves the accepted draft.
/// </summary>
public sealed class WriteFixTool(IReadOnlyList<string> takenIds, IReadOnlyList<string> dependOn, Func<IReadOnlyList<TaskDocument>, PlanReport> check) : ITool
{
    public const string ToolName = "write_fix";
    public const int MaxTasks = 3;
    public const int MaxTextBytes = 8 * 1024;
    public const int MaxTitle = 100;

    private static readonly HashSet<string> Fields = ["title", "explanation", "looked_at", "tasks"];
    private static readonly HashSet<string> TaskKeys = ["title", "objective", "criteria", "scope", "proof", "tier", "covers", "setup", "setup_inputs", "proof_name"];

    public string Name => ToolName;

    public bool IsReadOnly => false;

    /// <summary>M3-22a (review F-01): the feature's setup, given to each fix task whose planner gave none.</summary>
    public FixSetup Inherited { get; init; } = FixSetup.None;

    /// <summary>The latest accepted proposal in this session, or null.</summary>
    public FixDraft? Latest { get; private set; }

    public ToolDefinition Definition { get; } = new(
        ToolName,
        "Propose the whole fix: a short title, the explanation in plain words, one line on what you looked at, and its tasks. "
        + "Each call replaces the previous proposal; nothing is kept when any field is invalid, and the errors are listed.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["title","explanation","looked_at","tasks"],"properties":{
          "title":{"type":"string","description":"What the fix does, in a few plain words."},
          "explanation":{"type":"string","description":"For a non-developer: what went wrong, why, and what you propose. Short paragraphs, no code."},
          "looked_at":{"type":"string","description":"One short line: what you read to find the cause."},
          "tasks":{"type":"array","minItems":1,"maxItems":3,"items":{"type":"object","additionalProperties":false,
            "required":["title","objective","criteria","scope","proof","tier","covers"],"properties":{
            "title":{"type":"string"},"objective":{"type":"string"},
            "criteria":{"type":"array","items":{"type":"string"},"description":"Up to five checkable acceptance criteria."},
            "scope":{"type":"array","items":{"type":"string"},"description":"Path globs the task may write."},
            "proof":{"type":"array","items":{"type":"string"},"description":"Commands that show the criteria hold, one per entry."},
            "proof_name":{"type":"string","description":"Optional: a short plain name for that proof (the cart test)."},
            "tier":{"type":"string","enum":["simple","normal","complex"]},
            "covers":{"type":"array","items":{"type":"string"},"description":"The unmet goals it delivers, by reference (G1...)."},
            "setup":{"type":"array","items":{"type":"string"},"description":"Optional: commands that install the project's dependencies; omit to keep the feature's."},
            "setup_inputs":{"type":"array","items":{"type":"string"},"description":"Optional: the files those commands read."}}}}}}
        """));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var validated = Validate(args, takenIds, dependOn, check, Inherited);
        if (!validated.TryGetValue(out var draft))
            return Task.FromResult(ToolOutput.Error("fix not written:\n" + string.Join('\n', validated.Error.Select(e => $"- {e.Code}: {e.Detail}"))));
        Latest = draft;
        return Task.FromResult(ToolOutput.Ok($"fix written: {draft.Tasks.Count} task(s), {string.Join(", ", draft.Tasks.Select(t => t.TaskId))}. Finish with one short line."));
    }

    /// <summary>
    /// Pure: the draft with app-given ids and its files, or every problem found. <paramref name="takenIds"/> are every id the
    /// feature uses (its task files and a final-fix task that lives only in its state); <paramref name="dependOn"/> are its task
    /// files' ids, which each fix task depends on (the state-only final-fix task is integrated already and is not a file).
    /// </summary>
    public static Result<FixDraft, IReadOnlyList<DeliveryError>> Validate(JsonElement args, IReadOnlyList<string> takenIds,
        IReadOnlyList<string> dependOn, Func<IReadOnlyList<TaskDocument>, PlanReport> check, FixSetup? inherited = null)
    {
        ArgumentNullException.ThrowIfNull(takenIds);
        ArgumentNullException.ThrowIfNull(dependOn);
        ArgumentNullException.ThrowIfNull(check);
        var errors = new List<DeliveryError>();
        void Bad(string detail) => errors.Add(new(FixCodes.Invalid, detail));
        if (args.ValueKind != JsonValueKind.Object)
            return Result.Fail<FixDraft, IReadOnlyList<DeliveryError>>([new(FixCodes.Invalid, "the arguments must be an object")]);
        foreach (var unknown in args.EnumerateObject().Where(p => !Fields.Contains(p.Name)))
            Bad($"unknown field `{unknown.Name}`");
        var title = Text(args, "title", Bad, MaxTitle);
        var explanation = Text(args, "explanation", Bad, MaxTextBytes);
        var lookedAt = Text(args, "looked_at", Bad, 300);
        var items = args.TryGetProperty("tasks", out var t) && t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().ToList() : null;
        if (items is null || items.Count is 0 or > MaxTasks)
            Bad($"`tasks` must list 1 to {MaxTasks} tasks; a fix stays small");
        var fields = (items ?? []).Select((item, i) => TaskFields(item, i, Bad, inherited ?? FixSetup.None)).ToList();
        if (errors.Count > 0)
            return Result.Fail<FixDraft, IReadOnlyList<DeliveryError>>(errors);

        var ids = new List<string>(takenIds);
        var before = new List<string>(dependOn);
        var files = new List<FixTaskFile>();
        var docs = new List<TaskDocument>();
        foreach (var f in fields)
        {
            var id = FinalVerification.NextId(ids);
            var text = f!.Render(id, [.. before]);
            var parsed = TaskDocument.Parse(text);
            if (!parsed.TryGetValue(out var doc))
            {
                errors.Add(parsed.Error with { Detail = $"task “{f.Title}”: {parsed.Error.Detail}" });
                continue;
            }
            ids.Add(id);
            before.Add(id);
            files.Add(new FixTaskFile(id, text));
            docs.Add(doc);
        }
        if (errors.Count == 0)
        {
            var report = check(docs);
            errors.AddRange(report.Errors.Select(e => new DeliveryError(e.Code, e.Detail)));
        }
        return errors.Count == 0
            ? new FixDraft(Redact(title!), Redact(explanation!), Redact(lookedAt!), files)
            : Result.Fail<FixDraft, IReadOnlyList<DeliveryError>>(errors);
    }

    private static FixTaskFields? TaskFields(JsonElement item, int index, Action<string> bad, FixSetup inherited)
    {
        var where = $"tasks[{index}]";
        if (item.ValueKind != JsonValueKind.Object)
        {
            bad($"{where} must be an object");
            return null;
        }
        foreach (var unknown in item.EnumerateObject().Where(p => !TaskKeys.Contains(p.Name)))
            bad($"{where}: unknown field `{unknown.Name}`; ids and dependencies are the app's");
        var title = Text(item, "title", m => bad($"{where}: {m}"), MaxTitle);
        var objective = Text(item, "objective", m => bad($"{where}: {m}"), MaxTextBytes);
        var criteria = List(item, "criteria", m => bad($"{where}: {m}"));
        var scope = List(item, "scope", m => bad($"{where}: {m}"));
        var proof = List(item, "proof", m => bad($"{where}: {m}"));
        var covers = List(item, "covers", m => bad($"{where}: {m}"));
        var setup = item.TryGetProperty("setup", out _) ? List(item, "setup", m => bad($"{where}: {m}")) : [];
        var inputs = item.TryGetProperty("setup_inputs", out _) ? List(item, "setup_inputs", m => bad($"{where}: {m}")) : [];
        if (setup is { Count: 0 }) // none given: the feature's own setup, so the fix's workspace is prepared like its tasks'
            (setup, inputs) = ([.. inherited.Setup], [.. inherited.Inputs]);
        var tierText = item.TryGetProperty("tier", out var tt) && tt.ValueKind == JsonValueKind.String ? tt.GetString() : null;
        TaskTier? tier = tierText switch { "simple" => TaskTier.Simple, "normal" => TaskTier.Normal, "complex" => TaskTier.Complex, _ => null };
        if (tier is null)
            bad($"{where}: `tier` must be simple, normal or complex");
        if (criteria is { Count: 0 or > 5 })
            bad($"{where}: `criteria` needs 1 to 5 entries");
        if (scope is { Count: 0 })
            bad($"{where}: `scope` needs at least one path glob");
        if (proof is { Count: 0 })
            bad($"{where}: `proof` needs at least one command");
        return title is null || objective is null || criteria is null || scope is null || proof is null || covers is null || tier is null
            || setup is null || inputs is null
            ? null
            : new FixTaskFields(title.ReplaceLineEndings(" "), objective, criteria, scope, proof, tier.Value, covers) {
                Setup = setup,
                SetupInputs = inputs,
                Skills = inherited.Skills,
                // M3-22d: display only; a missing or unusable name falls back to the first proof line
                ProofName = TaskDocument.PlainProofName(item.TryGetProperty("proof_name", out var pn) && pn.ValueKind == JsonValueKind.String ? pn.GetString()?.Trim() : null),
            };
    }

    private static string? Text(JsonElement obj, string key, Action<string> bad, int maxBytes)
    {
        var value = obj.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
        if (string.IsNullOrEmpty(value))
        {
            bad($"`{key}` must be a non-empty string");
            return null;
        }
        if (Encoding.UTF8.GetByteCount(value) > maxBytes)
        {
            bad($"`{key}` is too long");
            return null;
        }
        return value;
    }

    private static List<string>? List(JsonElement obj, string key, Action<string> bad)
    {
        if (!obj.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            bad($"`{key}` must be an array of strings");
            return null;
        }
        var items = list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!.Trim()).ToList();
        if (items.Count != list.GetArrayLength() || items.Any(string.IsNullOrEmpty))
        {
            bad($"every `{key}` entry must be a non-empty string");
            return null;
        }
        return items;
    }

    /// <summary>DLV-048: model-written text shown to people or stored is redacted fail-closed.</summary>
    private static string Redact(string text) => ProofRunner.RedactOrWithhold(SecretRedactor.Redact, text);
}

/// <summary>M3-22a (review F-01): setup commands and their inputs a fix task inherits from its feature.</summary>
public sealed record FixSetup(IReadOnlyList<string> Setup, IReadOnlyList<string> Inputs)
{
    /// <summary>M3-22k: the feature's skills (each session gets its role's); a fix task always lists them.</summary>
    public IReadOnlyList<string> Skills { get; init; } = [];

    public static FixSetup None { get; } = new([], []);
}

using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Planner;

/// <summary>A plan that passed the parsers, with its files as repository-relative paths (<c>/</c>-separated).</summary>
public sealed record PlanDraft(SpecDocument Spec, TaskSet Tasks, IReadOnlyList<KeyValuePair<string, string>> Files);

/// <summary>
/// <c>write_plan</c> (RPL-002): the planner's only write. One call carries the whole plan (spec, every task, proposed
/// skills) and replaces the draft, so a correction that drops or renames tasks leaves no stale file. The model passes
/// contents, never paths: the app builds <c>.kodemancer/specs/&lt;id&gt;/spec.md</c>, <c>tasks/&lt;task&gt;.md</c> and
/// <c>skills/&lt;name&gt;/SKILL.md</c> from validated ids. Everything is parsed (M2-04) before the first byte; any problem
/// refuses the whole call with coded errors. A link that redirects a target outside its expected place is refused.
/// </summary>
public sealed class WritePlanTool(string specId) : ITool
{
    public const string ToolName = "write_plan";
    public const int MaxFileBytes = 64 * 1024;
    public const string SkillFile = "SKILL.md";

    private static readonly HashSet<string> Fields = ["spec", "tasks", "skills"];

    public string Name => ToolName;

    public bool IsReadOnly => false;

    /// <summary>The latest plan written in this session, or null.</summary>
    public PlanDraft? Latest { get; private set; }

    public ToolDefinition Definition { get; } = new(
        ToolName,
        "Write the whole plan: spec.md, every task file and any proposed skill. Each call replaces the previous plan; "
        + "nothing is written when any file is invalid, and the errors are listed.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["spec","tasks"],"properties":{
          "spec":{"type":"string","description":"The full spec.md."},
          "tasks":{"type":"array","items":{"type":"string"},"description":"The full text of each task file."},
          "skills":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["name","content"],"properties":{
            "name":{"type":"string"},"content":{"type":"string","description":"The full SKILL.md."}}}}}}
        """));

    public static string SpecFolder(string specId) => $"{DeliveryPaths.FolderName}/specs/{specId}";

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var validated = Validate(args, specId);
        if (!validated.TryGetValue(out var draft))
        {
            return Task.FromResult(ToolOutput.Error("plan not written:\n" + string.Join('\n', validated.Error.Select(e => $"- {e.Code}: {e.Detail}"))));
        }
        var warnings = new List<DeliveryError>();
        var failure = CaseClash(ctx.Sandbox, draft)
            ?? draft.Files.Select(f => WriteFile(ctx.Sandbox, f.Key, f.Value)).FirstOrDefault(e => e is not null)
            ?? RemoveStale(ctx.Sandbox, $"{SpecFolder(specId)}/tasks", draft.Files, skills: false, warnings)
            ?? RemoveStale(ctx.Sandbox, $"{SpecFolder(specId)}/skills", draft.Files, skills: true, warnings);
        if (failure is not null)
        {
            return Task.FromResult(ToolOutput.Error($"{failure.Code}: {failure.Detail}"));
        }
        Latest = draft;
        var notes = string.Concat(warnings.Select(w => $"\nwarning: {w.Code}: {w.Detail}"));
        return Task.FromResult(ToolOutput.Ok($"plan written: spec.md and {draft.Tasks.Tasks.Count} task file(s). The app checks it when you finish.{notes}"));
    }

    /// <summary>Pure: the parsed plan and its target paths, or every problem found (coded with the parser's codes).</summary>
    public static Result<PlanDraft, IReadOnlyList<DeliveryError>> Validate(JsonElement args, string specId)
    {
        var errors = new List<DeliveryError>();
        void Bad(string code, string detail) => errors.Add(new(code, detail));
        if (args.ValueKind != JsonValueKind.Object)
        {
            return Result.Fail<PlanDraft, IReadOnlyList<DeliveryError>>([new(PlannerCodes.PlanInvalid, "the arguments must be an object")]);
        }
        foreach (var unknown in args.EnumerateObject().Where(p => !Fields.Contains(p.Name)))
            Bad(PlannerCodes.PlanInvalid, $"unknown field `{unknown.Name}`; paths are built by the app");
        var folder = SpecFolder(specId);
        var files = new List<KeyValuePair<string, string>>();
        var specText = args.TryGetProperty("spec", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()! : null;
        var spec = specText is null ? Result.Fail<SpecDocument, DeliveryError>(new(PlannerCodes.PlanInvalid, "`spec` must be a string")) : SpecDocument.Parse(specText);
        if (!spec.IsSuccess)
            Bad(spec.Error.Code, "spec.md: " + spec.Error.Detail);
        else if (spec.Value.Id != specId)
            Bad(DeliveryCodes.IdMismatch, $"spec.md: id must be `{specId}`, not `{spec.Value.Id}`");
        else if (spec.Value.Status != SpecStatus.Draft)
            Bad(PlannerCodes.PlanInvalid, "spec.md: status must be DRAFT; approval is the app's");
        else
            files.Add(new($"{folder}/spec.md", specText!));

        var taskTexts = Strings(args, "tasks", Bad);
        var named = taskTexts.Select((t, i) => (Name: TaskDocument.Parse(t) is { IsSuccess: true } p ? p.Value.Id + ".md" : $"tasks[{i}]", Text: t)).ToList();
        var tasks = TaskSet.Parse(named);
        errors.AddRange(tasks.Problems.Select(p => p.Error with { Detail = $"{p.FileName}: {p.Error.Detail}" }));
        files.AddRange(tasks.Tasks.Select(t => new KeyValuePair<string, string>($"{folder}/tasks/{t.Id}.md", named.First(n => n.Name == t.Id + ".md").Text)));

        var listed = tasks.Tasks.SelectMany(t => t.Skills).ToHashSet(StringComparer.Ordinal);
        var skills = args.TryGetProperty("skills", out var sk) && sk.ValueKind == JsonValueKind.Array ? sk.EnumerateArray().ToList() : [];
        foreach (var skill in skills)
        {
            var name = skill.ValueKind == JsonValueKind.Object && skill.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
            var content = skill.ValueKind == JsonValueKind.Object && skill.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            if (!DeliveryIds.IsValid(name))
                Bad(DeliveryCodes.InvalidId, $"skill name `{name}` is not valid (letters, digits, - and _)");
            else if (!listed.Contains(name!))
                Bad(PlannerCodes.SkillUnused, $"skill `{name}` is listed by no task's skills");
            else if (string.IsNullOrWhiteSpace(content))
                Bad(PlannerCodes.PlanInvalid, $"skill `{name}` has no content");
            else
                files.Add(new($"{folder}/skills/{name}/{SkillFile}", content));
        }
        if (files.GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } dup)
            Bad(DeliveryCodes.DuplicateId, $"`{dup.Key}` is given more than once");
        foreach (var big in files.Where(f => Encoding.UTF8.GetByteCount(f.Value) > MaxFileBytes))
            Bad(PlannerCodes.PlanInvalid, $"`{big.Key}` is over {MaxFileBytes / 1024} KiB");
        return errors.Count == 0
            ? Result.Ok<PlanDraft, IReadOnlyList<DeliveryError>>(new PlanDraft(spec.Value, tasks, files))
            : Result.Fail<PlanDraft, IReadOnlyList<DeliveryError>>(errors);
    }

    private static List<string> Strings(JsonElement args, string key, Action<string, string> bad)
    {
        if (!args.TryGetProperty(key, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            bad(PlannerCodes.PlanInvalid, $"`{key}` must be an array of strings");
            return [];
        }
        var items = list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();
        if (items.Count != list.GetArrayLength())
            bad(PlannerCodes.PlanInvalid, $"every `{key}` entry must be a string");
        return items;
    }

    /// <summary>The target must resolve to exactly its own path: a link anywhere on the way is refused, not followed.</summary>
    private static Result<string, DeliveryError> Place(PathSandbox sandbox, string relative, bool forWrite)
    {
        var resolved = forWrite ? sandbox.ResolveForWrite(relative) : sandbox.Resolve(relative);
        if (!resolved.TryGetValue(out var p))
            return new DeliveryError(PlannerCodes.PlanPathRefused, resolved.Error);
        return PathSandbox.PathComparer.Equals(sandbox.ToRelative(p.Real), relative)
            ? p.Physical
            : new DeliveryError(PlannerCodes.PlanPathRefused, $"`{relative}` resolves to `{sandbox.ToRelative(p.Real)}`; links are not followed");
    }

    private static DeliveryError? WriteFile(PathSandbox sandbox, string relative, string text)
    {
        var place = Place(sandbox, relative, forWrite: true);
        if (!place.TryGetValue(out var path))
            return place.Error;
        var current = AtomicFile.Read(path);
        if (!current.TryGetValue(out var now))
            return current.Error;
        var written = AtomicFile.Write(path, Encoding.UTF8.GetBytes(text), now.Hash);
        return written.IsSuccess ? null : written.Error;
    }

    /// <summary>
    /// A task id that differs from an existing draft file only by case (<c>T01</c> vs <c>t01</c>) is refused before any
    /// write: Windows would keep the old name for the new content, and ids are unique case-insensitively.
    /// </summary>
    private DeliveryError? CaseClash(PathSandbox sandbox, PlanDraft draft)
    {
        var place = Place(sandbox, $"{SpecFolder(specId)}/tasks", forWrite: false);
        if (!place.TryGetValue(out var dir))
            return place.Error;
        try
        {
            var existing = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.md").Select(Path.GetFileName).OfType<string>().ToList() : [];
            var clash = draft.Tasks.Tasks.Select(t => t.Id + ".md")
                .SelectMany(n => existing.Where(e => string.Equals(e, n, StringComparison.OrdinalIgnoreCase) && !string.Equals(e, n, StringComparison.Ordinal)).Select(e => (n, e)))
                .FirstOrDefault();
            return clash == default ? null : new DeliveryError(DeliveryCodes.IdMismatch, $"task file `{clash.n}` differs only by case from the existing `{clash.e}`; keep one spelling");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>
    /// Replace semantics: draft task files, or skill folders' SKILL.md, that the new plan no longer has. Each candidate is
    /// checked like a write target (review F1): a linked folder or file, or one whose real path is not its own place, is
    /// left alone and reported as a <c>plan_path_refused</c> warning, never followed or deleted.
    /// </summary>
    private static DeliveryError? RemoveStale(PathSandbox sandbox, string relativeDir, IReadOnlyList<KeyValuePair<string, string>> keep, bool skills,
        List<DeliveryError> warnings)
    {
        var place = Place(sandbox, relativeDir, forWrite: false);
        if (!place.TryGetValue(out var dir))
            return place.Error;
        try
        {
            if (!Directory.Exists(dir))
                return null;
            var kept = keep.Select(k => k.Key).ToHashSet(PathSandbox.PathComparer);
            var stale = skills
                ? Directory.EnumerateDirectories(dir).Select(d => Path.Combine(d, SkillFile)).ToList()
                : Directory.EnumerateFiles(dir, "*.md").ToList();
            foreach (var file in stale.Where(f => !kept.Contains(sandbox.ToRelative(f))))
            {
                var relative = sandbox.ToRelative(file);
                var folderLinked = skills && FileKind.Of(Path.GetDirectoryName(file)!) == EntryKind.Link;
                if (folderLinked || FileKind.Of(file) == EntryKind.Link || !Place(sandbox, relative, forWrite: true).IsSuccess)
                {
                    warnings.Add(new(PlannerCodes.PlanPathRefused, $"`{relative}` is a link or resolves elsewhere; left in place"));
                    continue;
                }
                if (FileKind.Of(file) == EntryKind.Regular)
                    File.Delete(file);
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }
}

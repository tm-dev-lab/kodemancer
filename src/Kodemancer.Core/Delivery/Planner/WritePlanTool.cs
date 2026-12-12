using System.Text;
using System.Text.Json;
using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Core.Delivery.TryIt;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Planner;

/// <summary>A plan that passed the parsers, with its files as repository-relative paths (<c>/</c>-separated).</summary>
public sealed record PlanDraft(SpecDocument Spec, TaskSet Tasks, IReadOnlyList<KeyValuePair<string, string>> Files)
{
    /// <summary>M3-22k: the proposed skills, rendered into <see cref="Files"/> (front matter by the app, body by the model).</summary>
    public IReadOnlyList<SkillDocument> Skills { get; init; } = [];
}

/// <summary>
/// <c>write_plan</c> (RPL-002): the planner's only write. One call carries the whole plan (spec, every task, proposed
/// skills) and replaces the draft, so a correction that drops or renames tasks leaves no stale file. The model passes
/// contents, never paths: the app builds <c>.kodemancer/specs/&lt;id&gt;/spec.md</c>, <c>tasks/&lt;task&gt;.md</c> and
/// <c>skills/&lt;name&gt;/SKILL.md</c> from validated ids. M3-22k: a skill has a role (builder or reviewer) and a one-line
/// description; the app writes its front matter, and for a proposal that improves a project skill (<c>.kodemancer/skills/</c>)
/// the hash of the project file read now (<c>replaces</c>), so approval never replaces a change made after it. The planner
/// never writes the project folder: approval does. M3-22i: <c>try_it</c> (how the person tries the finished work) is required;
/// the app appends it to <c>spec.md</c> as the "How to try it" section, so it is approved with the plan. Everything is parsed (M2-04) before the first byte; any problem
/// refuses the whole call with coded errors. A link that redirects a target outside its expected place is refused.
/// </summary>
public sealed class WritePlanTool(string specId) : ITool
{
    public const string ToolName = "write_plan";
    public const int MaxFileBytes = 64 * 1024;
    public const string SkillFile = SkillDocument.FileName;

    private static readonly HashSet<string> Fields = ["spec", "tasks", "skills", "try_it"];

    public string Name => ToolName;

    public bool IsReadOnly => false;

    /// <summary>The latest plan written in this session, or null.</summary>
    public PlanDraft? Latest { get; private set; }

    public ToolDefinition Definition { get; } = new(
        ToolName,
        "Write the whole plan: spec.md, every task file, how to try the finished work, and any proposed skill (new, or an improvement "
        + "of a project skill under its name). Each call replaces the previous plan; nothing is written when any part is invalid, and the errors are listed.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["spec","tasks","try_it"],"properties":{
          "spec":{"type":"string","description":"The full spec.md."},
          "try_it":{"type":"object","additionalProperties":false,"required":["kind","summary"],"description":"How the person tries the finished work, in plain words, with only commands the project has or the plan adds. The final check drops any it cannot find in the project.","properties":{
            "kind":{"type":"string","enum":["run","library","none"],"description":"run: something to start; library: a part to use in code; none: an internal change with nothing to run."},
            "summary":{"type":"string","description":"One short line for the plan, with commands in backticks."},
            "steps":{"type":"array","maxItems":6,"items":{"type":"object","additionalProperties":false,"required":["label","command"],"properties":{
              "label":{"type":"string","description":"A plain step title (Start the app)."},"command":{"type":"string"},"note":{"type":"string"}}},"description":"run: the steps in order, one command each."},
            "look_at":{"type":"object","additionalProperties":false,"required":["text"],"properties":{"text":{"type":"string"},"address":{"type":"string"}},"description":"run: what to look at, and the address to open."},
            "request":{"type":"object","additionalProperties":false,"required":["text","command"],"properties":{"text":{"type":"string"},"command":{"type":"string"}},"description":"run: an example request the project's docs show."},
            "source":{"type":"object","additionalProperties":false,"required":["file"],"properties":{"file":{"type":"string"},"section":{"type":"string"}},"description":"run: the project guide the steps come from (a Markdown or text file such as README.md, never the plan itself), and its section."},
            "where":{"type":"object","additionalProperties":false,"required":["path","symbol","text"],"properties":{"path":{"type":"string"},"symbol":{"type":"string"},"text":{"type":"string"}},"description":"library: the file, the name to call, and one sentence."},
            "usage":{"type":"string","description":"library: one line of code that uses it."},
            "area":{"type":"string","description":"none: the part of the code that changed (the order code)."},
            "why_nothing":{"type":"string","description":"none: one sentence on why there is nothing to run."},
            "proof_command":{"type":"string","description":"library and none: the command that runs its tests."}}},
          "tasks":{"type":"array","items":{"type":"string"},"description":"The full text of each task file."},
          "skills":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["name","role","description","content"],"properties":{
            "name":{"type":"string"},
            "role":{"type":"string","enum":["builder","reviewer"],"description":"builder: guides the session that writes the code; reviewer: what to check and how to judge it."},
            "description":{"type":"string","description":"One line: what the skill covers."},
            "content":{"type":"string","description":"The guidance body in Markdown, without a front matter header."}}}}}}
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
        var guarded = Guard(ctx.Sandbox, draft);
        if (!guarded.TryGetValue(out draft))
            return Task.FromResult(ToolOutput.Error($"{guarded.Error.Code}: {guarded.Error.Detail}"));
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
        specText = WithTryIt(args, specText, errors);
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
        var docs = new List<SkillDocument>();
        foreach (var skill in skills)
        {
            string? Field(string key) => skill.ValueKind == JsonValueKind.Object && skill.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var (name, content, description, role) = (Field("name"), Field("content"), Field("description"), SkillDocument.ParseRole(Field("role")));
            if (!DeliveryIds.IsValid(name))
                Bad(DeliveryCodes.InvalidId, $"skill name `{name}` is not valid (letters, digits, - and _)");
            else if (!listed.Contains(name!))
                Bad(PlannerCodes.SkillUnused, $"skill `{name}` is listed by no task's skills");
            else if (role is null)
                Bad(PlannerCodes.PlanInvalid, $"skill `{name}`: role must be `builder` or `reviewer`");
            else if (string.IsNullOrWhiteSpace(description) || description.Length > SkillDocument.MaxDescription || description.AsSpan().IndexOfAny('\r', '\n') >= 0)
                Bad(PlannerCodes.PlanInvalid, $"skill `{name}`: description must be one line of at most {SkillDocument.MaxDescription} characters");
            else if (string.IsNullOrWhiteSpace(content))
                Bad(PlannerCodes.PlanInvalid, $"skill `{name}` has no content");
            else if (content.TrimStart().StartsWith("---", StringComparison.Ordinal))
                Bad(PlannerCodes.PlanInvalid, $"skill `{name}`: give the body only; the app writes the header");
            else if (Encoding.UTF8.GetByteCount(content) > SkillDocument.MaxBodyBytes)
                Bad(PlannerCodes.PlanInvalid, $"skill `{name}` is over {SkillDocument.MaxBodyBytes / 1024} KiB; keep it small and concrete (RPL-055)");
            else
            {
                var doc = new SkillDocument(name!, role.Value, description.Trim(), content);
                docs.Add(doc);
                files.Add(new($"{folder}/skills/{name}/{SkillFile}", doc.Render()));
            }
        }
        if (files.GroupBy(f => f.Key, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } dup)
            Bad(DeliveryCodes.DuplicateId, $"`{dup.Key}` is given more than once");
        foreach (var big in files.Where(f => Encoding.UTF8.GetByteCount(f.Value) > MaxFileBytes))
            Bad(PlannerCodes.PlanInvalid, $"`{big.Key}` is over {MaxFileBytes / 1024} KiB");
        return errors.Count == 0
            ? Result.Ok<PlanDraft, IReadOnlyList<DeliveryError>>(new PlanDraft(spec.Value, tasks, files) { Skills = docs })
            : Result.Fail<PlanDraft, IReadOnlyList<DeliveryError>>(errors);
    }

    /// <summary>
    /// M3-22k: a proposal under the name of a project skill records the hash of the project file read now (<c>replaces</c>);
    /// the project file is only read, through the sandbox, and a link on the way is refused.
    /// </summary>
    private static Result<PlanDraft, DeliveryError> Guard(PathSandbox sandbox, PlanDraft draft)
    {
        var files = draft.Files.ToList();
        foreach (var skill in draft.Skills)
        {
            var relative = $"{DeliveryPaths.FolderName}/skills/{skill.Name}/{SkillFile}";
            var place = Place(sandbox, relative, forWrite: false);
            if (!place.TryGetValue(out var path))
                return place.Error;
            var current = AtomicFile.Read(path);
            if (!current.TryGetValue(out var now))
                return current.Error;
            if (!now.Exists)
                continue;
            var at = files.FindIndex(f => f.Key.EndsWith($"/skills/{skill.Name}/{SkillFile}", StringComparison.Ordinal));
            files[at] = new(files[at].Key, (skill with { Replaces = now.Hash }).Render());
        }
        return draft with { Files = files };
    }

    /// <summary>
    /// M3-22i: <c>try_it</c> is required and checked (<see cref="TryItFields"/>); the app appends it to the spec as its section,
    /// so the planner never writes that section itself. Null when there is no spec text to append to.
    /// </summary>
    private static string? WithTryIt(JsonElement args, string? specText, List<DeliveryError> errors)
    {
        if (!args.TryGetProperty("try_it", out var field) || field.ValueKind == JsonValueKind.Null)
        {
            errors.Add(new(TryItCodes.Missing, "`try_it` is missing: say how the person tries the finished work (run, library or none)"));
            return specText;
        }
        var parsed = TryItFields.Parse(field);
        if (!parsed.TryGetValue(out var tryIt))
        {
            errors.AddRange(parsed.Error);
            return specText;
        }
        if (specText is null)
            return null;
        if (MarkdownSections.Split(FrontMatter.Parse(specText).TryGetValue(out var doc) ? doc.Body : specText).ContainsKey(TryItPlan.SectionTitle))
        {
            errors.Add(new(TryItCodes.Invalid, $"spec.md: leave out `## {TryItPlan.SectionTitle}`; the app writes it from `try_it`"));
            return specText;
        }
        return specText.TrimEnd() + "\n\n" + tryIt.RenderSection();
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

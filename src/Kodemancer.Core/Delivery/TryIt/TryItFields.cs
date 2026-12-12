using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.TryIt;

/// <summary>
/// M3-22i: reads and checks <c>write_plan</c>'s <c>try_it</c> (and the JSON block of the spec section, the same shape). Pure:
/// every problem is a coded error, never an exception. The rules keep it short and plain: one line per text and command, a few
/// steps, only the fields of its kind, and paths that stay inside the project. Whether the commands exist is the final check's
/// question (<see cref="TryItCheck"/>), on the finished work.
/// </summary>
public static class TryItFields
{
    public const int MaxSteps = 6;
    public const int MaxText = 300;
    public const int MaxLabel = 80;
    public const int MaxCommand = 300;
    public const int MaxPath = 200;

    private static readonly Dictionary<TryItKind, string[]> KindFields = new()
    {
        [TryItKind.Run] = ["steps", "look_at", "request", "source"],
        [TryItKind.Library] = ["where", "usage", "proof_command"],
        [TryItKind.None] = ["area", "why_nothing", "proof_command"],
    };

    private static readonly HashSet<string> Known = ["kind", "summary", "steps", "look_at", "request", "where", "usage", "area", "why_nothing", "proof_command", "source"];

    public static Result<TryItPlan, IReadOnlyList<DeliveryError>> Parse(JsonElement e)
    {
        var errors = new List<DeliveryError>();
        void Bad(string detail) => errors.Add(new(TryItCodes.Invalid, "try_it: " + detail));
        if (e.ValueKind != JsonValueKind.Object)
            return Fail([new(TryItCodes.Invalid, "try_it must be an object")]);
        foreach (var unknown in e.EnumerateObject().Where(p => !Known.Contains(p.Name)))
            Bad($"unknown field `{unknown.Name}`");
        var kindText = Text(e, "kind", 20, Bad);
        TryItKind? kind = kindText switch { "run" => TryItKind.Run, "library" => TryItKind.Library, "none" => TryItKind.None, _ => null };
        if (kind is null)
        {
            Bad("`kind` must be `run`, `library` or `none`");
            return Fail(errors);
        }
        foreach (var stray in KindFields.Where(k => k.Key != kind).SelectMany(k => k.Value).Except(KindFields[kind.Value]).Where(f => e.TryGetProperty(f, out _)))
            Bad($"`{stray}` does not belong to kind `{kindText}`");
        var summary = Text(e, "summary", MaxText, Bad, required: true);
        var steps = new List<TryItStep>();
        if (e.TryGetProperty("steps", out var list))
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxSteps)
                Bad($"`steps` must be a list of at most {MaxSteps}");
            else
            {
                foreach (var (step, i) in list.EnumerateArray().Select((s, i) => (s, i + 1)))
                {
                    void StepBad(string d) => Bad($"step {i}: {d}");
                    if (step.ValueKind != JsonValueKind.Object || step.EnumerateObject().Any(p => p.Name is not ("label" or "command" or "note")))
                    {
                        StepBad("must be an object with `label`, `command` and an optional `note`");
                        continue;
                    }
                    var label = Text(step, "label", MaxLabel, StepBad, required: true);
                    var command = Text(step, "command", MaxCommand, StepBad, required: true);
                    if (label is not null && command is not null)
                        steps.Add(new TryItStep(label, command, Text(step, "note", MaxText, StepBad)));
                }
            }
        }
        var lookAt = Object(e, "look_at", Bad, o => Text(o.Value, "text", MaxText, o.Bad, required: true) is { } t
            ? new TryItLookAt(t, Text(o.Value, "address", MaxCommand, o.Bad)) : null, "text", "address");
        var request = Object(e, "request", Bad, o => (Text(o.Value, "text", MaxText, o.Bad, required: true), Text(o.Value, "command", MaxCommand, o.Bad, required: true)) is ({ } t, { } c)
            ? new TryItRequest(t, c) : null, "text", "command");
        var where = Object(e, "where", Bad, o => (Path(o.Value, "path", o.Bad), Text(o.Value, "symbol", MaxLabel, o.Bad, required: true), Text(o.Value, "text", MaxText, o.Bad, required: true)) is ({ } p, { } s, { } t)
            ? new TryItWhere(p, s, t) : null, "path", "symbol", "text");
        var source = Object(e, "source", Bad, o => Path(o.Value, "file", o.Bad) is { } f ? new TryItSource(f, Text(o.Value, "section", MaxLabel, o.Bad)) : null, "file", "section");
        var plan = new TryItPlan(kind.Value, summary ?? string.Empty)
        {
            Steps = steps, LookAt = lookAt, Request = request, Where = where, Source = source,
            Usage = Text(e, "usage", MaxCommand, Bad), Area = Text(e, "area", MaxLabel, Bad), WhyNothing = Text(e, "why_nothing", MaxText, Bad),
            ProofCommand = Text(e, "proof_command", MaxCommand, Bad),
        };
        foreach (var (key, path) in new[] { ("source.file", source?.File), ("where.path", where?.Path) })
        {
            if (path is not null && InAppFolder(path))
                errors.Add(new(TryItCodes.AppFolder, $"try_it: `{key}` is in `.kodemancer/`, the plan's own text; name a file of the project"));
        }
        if (source is not null && !IsGuide(source.File))
            errors.Add(new(TryItCodes.NotAGuide, $"try_it: `source.file` must be a guide (a Markdown or text file such as README.md), not `{source.File}`"));
        switch (kind)
        {
            case TryItKind.Run when steps.Count == 0:
                Bad("kind `run` needs at least one step");
                break;
            case TryItKind.Library when !e.TryGetProperty("where", out _) || !e.TryGetProperty("usage", out _):
                Bad("kind `library` needs `where` and `usage`");
                break;
            case TryItKind.None when !e.TryGetProperty("area", out _) || !e.TryGetProperty("why_nothing", out _):
                Bad("kind `none` needs `area` and `why_nothing`");
                break;
        }
        return errors.Count == 0 ? Result.Ok<TryItPlan, IReadOnlyList<DeliveryError>>(plan) : Fail(errors);
    }

    private static Result<TryItPlan, IReadOnlyList<DeliveryError>> Fail(IReadOnlyList<DeliveryError> errors) =>
        Result.Fail<TryItPlan, IReadOnlyList<DeliveryError>>(errors);

    private readonly record struct Part(JsonElement Value, Action<string> Bad);

    private static T? Object<T>(JsonElement e, string key, Action<string> bad, Func<Part, T?> read, params string[] fields)
        where T : class
    {
        if (!e.TryGetProperty(key, out var o))
            return null;
        if (o.ValueKind != JsonValueKind.Object || o.EnumerateObject().Any(p => !fields.Contains(p.Name)))
        {
            bad($"`{key}` must be an object with {string.Join(", ", fields.Select(f => $"`{f}`"))}");
            return null;
        }
        return read(new Part(o, d => bad($"`{key}`: {d}")));
    }

    /// <summary>One line of plain text, trimmed, at most <paramref name="max"/> characters; absent (or JSON null) is null.</summary>
    private static string? Text(JsonElement e, string key, int max, Action<string> bad, bool required = false)
    {
        if (!e.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            if (required)
                bad($"`{key}` is missing");
            return null;
        }
        var text = v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : null;
        if (string.IsNullOrEmpty(text))
            bad($"`{key}` must be a non-empty string");
        else if (text.AsSpan().IndexOfAny('\r', '\n') >= 0)
            bad($"`{key}` must be one line");
        else if (text.Length > max)
            bad($"`{key}` is over {max} characters; keep it short");
        else
            return text;
        return null;
    }

    /// <summary>The app's own folder (spec, tasks, skills, state): text the planner or the app wrote, never the project's guide.</summary>
    public static bool InAppFolder(string relative) =>
        relative.Replace('\\', '/').TrimStart('/').Split('/')[0].Trim().Equals(".kodemancer", StringComparison.OrdinalIgnoreCase);

    /// <summary>A guide is prose with commands as code: Markdown or plain text (a source file's string literals are not code spans).</summary>
    public static bool IsGuide(string relative) =>
        System.IO.Path.GetExtension(relative).ToLowerInvariant() is ".md" or ".markdown" or ".txt";

    /// <summary>A plain relative path inside the project (<c>/</c>-separated): never rooted, never <c>..</c>, no drive or stream.</summary>
    private static string? Path(JsonElement e, string key, Action<string> bad)
    {
        if (Text(e, key, MaxPath, bad, required: true) is not { } path)
            return null;
        var plain = !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal) && !path.Contains(':', StringComparison.Ordinal)
            && path.Split('/').All(s => s.Length > 0 && s != "." && s != "..");
        if (plain)
            return path;
        bad($"`{key}` must be a relative path inside the project, with `/` (not `{path}`)");
        return null;
    }
}

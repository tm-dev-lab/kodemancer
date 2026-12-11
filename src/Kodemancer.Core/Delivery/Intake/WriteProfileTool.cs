using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;

namespace Kodemancer.Core.Delivery.Intake;

/// <summary>What the model writes with <c>write_profile</c>; the app adds the facts (commit, files, part, timing).</summary>
public sealed record ProfileContent(
    string WhatItIs,
    string Layout,
    IReadOnlyList<ProfileStep> Steps,
    string BuildNotes,
    string Conventions,
    IReadOnlyList<string> Commands,
    IReadOnlyList<ProfileNote> Notes,
    ProfileQuestion? Question);

/// <summary>
/// <c>write_profile</c> (M3-23): the analysis' only write. The model passes the profile's content, never a path: the app
/// writes exactly <c>.kodemancer/project.md</c> (<paramref name="paths"/>), so nothing outside <c>.kodemancer</c> can change
/// and no other agent's notes can be rewritten (principle 1: in code, not in the prompt). Everything is validated before
/// the first byte; a refused call writes nothing and lists the problems. A note the app did not find is refused.
/// </summary>
public sealed class WriteProfileTool(DeliveryPaths paths, IReadOnlyCollection<string> knownNotes, Func<ProfileContent, ProjectProfile> facts) : ITool
{
    public const string ToolName = "write_profile";
    public const int MaxTextChars = 4_000;
    public const int MaxItems = 20;
    public const int MaxLabelChars = 40;

    private static readonly HashSet<string> Fields = ["what_it_is", "layout", "steps", "build_notes", "conventions", "commands", "notes", "question"];

    public string Name => ToolName;

    public bool IsReadOnly => false;

    /// <summary>The profile written in this session, or null.</summary>
    public ProjectProfile? Latest { get; private set; }

    public ToolDefinition Definition { get; } = new(
        ToolName,
        "Write the project profile once you understand the project. Each call replaces the whole profile; nothing is written "
        + "when a field is invalid, and the problems are listed.",
        ToolArgs.Schema("""
        {"type":"object","additionalProperties":false,"required":["what_it_is","layout","steps","conventions","commands"],"properties":{
          "what_it_is":{"type":"string","description":"What the project is and who uses it, in two or three plain sentences."},
          "layout":{"type":"string","description":"The main folders and what each holds."},
          "steps":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["label","command"],"properties":{
            "label":{"type":"string","description":"A short plain label, like Install or Run the tests."},
            "command":{"type":"string","description":"The exact command, as the repository's own files give it."}}},
            "description":"How the project is built and checked, in order, taken from its own files."},
          "build_notes":{"type":"string","description":"What those commands need (a service running, a tool installed); empty if nothing."},
          "conventions":{"type":"string","description":"Habits the code follows that a new change must keep."},
          "commands":{"type":"array","items":{"type":"string"},"description":"Commands safe to run without asking, as patterns (a trailing * for any arguments)."},
          "notes":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["path","holds"],"properties":{
            "path":{"type":"string"},"holds":{"type":"string","description":"What the file is about, in a few words."}}},
            "description":"One entry per notes file for other AI tools listed in the snapshot."},
          "question":{"type":"object","additionalProperties":false,"required":["text","options","recommended"],"properties":{
            "text":{"type":"string"},"options":{"type":"array","items":{"type":"string"}},
            "recommended":{"type":"integer","description":"The index of the recommended option, from 0."}},
            "description":"Only when the repository contradicts itself on something that matters."}}}
        """));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        var validated = Validate(args, knownNotes);
        if (!validated.TryGetValue(out var content))
            return Task.FromResult(ToolOutput.Error("profile not written:\n" + string.Join('\n', validated.Error.Select(e => "- " + e))));
        var profile = facts(content);
        var current = AtomicFile.Read(paths.ProfileFile);
        if (!current.TryGetValue(out var file))
            return Task.FromResult(ToolOutput.Error($"{current.Error.Code}: {current.Error.Detail}"));
        var written = AtomicFile.Write(paths.ProfileFile, profile.Bytes(), file.Hash);
        if (!written.IsSuccess)
            return Task.FromResult(ToolOutput.Error($"{written.Error.Code}: {written.Error.Detail}"));
        Latest = profile;
        return Task.FromResult(ToolOutput.Ok("profile written. Finish with one short line and no tool calls."));
    }

    /// <summary>Pure: the content, or every problem found (model-facing words).</summary>
    public static Result<ProfileContent, IReadOnlyList<string>> Validate(JsonElement args, IReadOnlyCollection<string> knownNotes)
    {
        ArgumentNullException.ThrowIfNull(knownNotes);
        var errors = new List<string>();
        if (args.ValueKind != JsonValueKind.Object)
            return Result.Fail<ProfileContent, IReadOnlyList<string>>(["the arguments must be an object"]);
        foreach (var unknown in args.EnumerateObject().Where(p => !Fields.Contains(p.Name)))
            errors.Add($"unknown field `{unknown.Name}`; the app chooses the file");
        string Text(string key, bool required)
        {
            var value = ToolArgs.Text(args, key, required, out var error);
            if (error is not null)
                errors.Add(error);
            if (value is not null && value.Length > MaxTextChars)
                errors.Add($"`{key}` is longer than {MaxTextChars} characters");
            if (value is not null && value.ReplaceLineEndings("\n").Split('\n').Any(l => l.TrimStart().StartsWith('#')))
                errors.Add($"`{key}` must not contain Markdown headings (lines starting with #)");
            return value?.Trim() ?? "";
        }
        var what = Text("what_it_is", required: true);
        if (what.Length == 0 && errors.Count == 0)
            errors.Add("`what_it_is` must not be empty");
        var content = new ProfileContent(what, Text("layout", false), Steps(args, errors), Text("build_notes", false), Text("conventions", false),
            Commands(args, errors), Notes(args, knownNotes, errors), Question(args, errors));
        return errors.Count == 0 ? Result.Ok<ProfileContent, IReadOnlyList<string>>(content) : Result.Fail<ProfileContent, IReadOnlyList<string>>(errors);
    }

    private static List<ProfileStep> Steps(JsonElement args, List<string> errors)
    {
        var steps = new List<ProfileStep>();
        foreach (var item in Array(args, "steps", errors))
        {
            var label = Line(item, "label", errors, MaxLabelChars);
            var command = Line(item, "command", errors, MaxTextChars);
            if (label.Contains(": ", StringComparison.Ordinal))
                errors.Add($"step label `{label}` must not contain \": \"");
            if (label.Length > 0 && command.Length > 0)
                steps.Add(new ProfileStep(label, command));
        }
        return steps;
    }

    private static List<string> Lines(JsonElement args, string key, List<string> errors) =>
        Array(args, key, errors).Select(e => e.ValueKind == JsonValueKind.String ? OneLine(e.GetString() ?? "", key, errors) : Wrong(key, errors))
            .Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// LTP-072, M3-23 review F-01: a proposed command is refused here, so the model corrects it, by the same check the summary
    /// page applies when the person saves the commands (<see cref="ProposedCommands"/>).
    /// </summary>
    private static List<string> Commands(JsonElement args, List<string> errors)
    {
        var commands = Lines(args, "commands", errors).Select(c => GlobPattern.NormalizeWhitespace(c)).Distinct(StringComparer.Ordinal).ToList();
        foreach (var refusal in commands.Select(ProposedCommands.Check).OfType<ProposedCommandRefusal>())
            errors.Add($"`commands`: `{refusal.Pattern}` {Why(refusal)} ({refusal.Code})");
        return commands;
    }

    /// <summary>Model-facing words for a refused command.</summary>
    private static string Why(ProposedCommandRefusal r) => r.Code switch
    {
        ProposedCommandCodes.AnyProgram => "would allow any program; name the program",
        ProposedCommandCodes.RunsAnyCode => $"would let `{r.Program}` run any code; list the exact command",
        ProposedCommandCodes.Privilege => "needs administrator rights and is never run without asking",
        ProposedCommandCodes.AnySubcommand => $"would allow any `{r.Program}` subcommand (publishing and installing included); write the subcommand out",
        ProposedCommandCodes.Deletes => "deletes files and is never run without asking",
        ProposedCommandCodes.Network => "reaches the network and is never run without asking",
        ProposedCommandCodes.Deploys => $"would let `{r.Program}` deploy, apply or delete outside the project; it is never run without asking",
        _ => $"is never run without asking: {r.Detail}",
    };

    private static List<ProfileNote> Notes(JsonElement args, IReadOnlyCollection<string> known, List<string> errors)
    {
        var notes = new List<ProfileNote>();
        foreach (var item in Array(args, "notes", errors))
        {
            var path = Line(item, "path", errors, 200);
            if (path.Length > 0 && !known.Contains(path))
                errors.Add($"`{path}` is not one of the notes files listed in the snapshot");
            else if (path.Length > 0)
                notes.Add(new ProfileNote(path, Line(item, "holds", errors, 120)));
        }
        return notes;
    }

    private static ProfileQuestion? Question(JsonElement args, List<string> errors)
    {
        if (!args.TryGetProperty("question", out var q) || q.ValueKind == JsonValueKind.Null)
            return null;
        if (q.ValueKind != JsonValueKind.Object)
        {
            errors.Add("`question` must be an object");
            return null;
        }
        var text = Line(q, "text", errors, 400);
        var options = Lines(q, "options", errors);
        var recommended = q.TryGetProperty("recommended", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetInt32(out var i) ? i : -1;
        if (options.Count is < 2 or > 4)
            errors.Add("`question.options` must have two to four different answers");
        if (recommended < 0 || recommended >= options.Count)
            errors.Add("`question.recommended` must be the index of one of the options");
        return text.Length > 0 ? new ProfileQuestion(text, options, Math.Max(0, recommended)) : null;
    }

    private static IEnumerable<JsonElement> Array(JsonElement args, string key, List<string> errors)
    {
        if (!args.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null)
            return [];
        if (v.ValueKind != JsonValueKind.Array)
        {
            errors.Add($"`{key}` must be a list");
            return [];
        }
        var items = v.EnumerateArray().ToList();
        if (items.Count > MaxItems)
            errors.Add($"`{key}` has more than {MaxItems} entries");
        return items.Take(MaxItems);
    }

    private static string Line(JsonElement item, string key, List<string> errors, int max)
    {
        if (item.ValueKind != JsonValueKind.Object)
            return Wrong(key, errors);
        var value = ToolArgs.Text(item, key, required: true, out var error);
        if (error is not null)
        {
            errors.Add(error);
            return "";
        }
        var line = OneLine(value ?? "", key, errors);
        if (line.Length > max)
            errors.Add($"`{key}` is longer than {max} characters");
        return line;
    }

    private static string OneLine(string value, string key, List<string> errors)
    {
        if (value.Contains('\n', StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal))
            errors.Add($"`{key}` must be one line");
        return value.Trim();
    }

    private static string Wrong(string key, List<string> errors)
    {
        errors.Add($"`{key}` has an entry of the wrong type");
        return "";
    }
}

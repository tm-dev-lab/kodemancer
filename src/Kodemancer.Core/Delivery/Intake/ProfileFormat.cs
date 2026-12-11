using System.Globalization;
using System.Text;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Intake;

/// <summary>
/// M3-23: the text of <c>.kodemancer/project.md</c>: YAML front matter (the analysis' facts) and plain Markdown sections a
/// person can read anywhere. Parsing never throws: a file that is not in this shape is <see cref="IntakeCodes.ProfileUnreadable"/>.
/// </summary>
public static class ProfileFormat
{
    /// <summary>Review F-03: the <c>usd</c> of an analysis run on a model with no price (never a silent $0.00).</summary>
    public const string UnknownUsd = "unknown";

    public const string WhatItIs = "What it is";
    public const string Layout = "Layout";
    public const string Build = "How it builds and proves itself";
    public const string Conventions = "Conventions";
    public const string Commands = "Proposed commands";
    public const string Notes = "Notes from other AI tools";
    public const string Question = "Open question";
    public const string Decided = "Decided";

    public const string Intro =
        "Written by Kodemancer's project analysis from this repository's own files. The planner reads it for every feature. "
        + "Change it by asking in the app.";

    public const string NotesLead = "Read as they are, never changed:";
    private const string RecommendedMark = " (recommended)";

    public static string Render(ProjectProfile p)
    {
        ArgumentNullException.ThrowIfNull(p);
        var b = new StringBuilder("---\n");
        b.Append(CultureInfo.InvariantCulture, $"profile: {p.Version}\n");
        b.Append("analyzed_commit: ").Append(p.AnalyzedCommit).Append('\n');
        b.Append("analyzed_at: ").Append(p.AnalyzedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)).Append('\n');
        b.Append(CultureInfo.InvariantCulture, $"files: {p.Files}\n");
        if (p.Focus is { } focus)
            b.Append("focus: \"").Append(focus.Replace("\\", "/", StringComparison.Ordinal).Replace("\"", "", StringComparison.Ordinal)).Append("\"\n");
        b.Append("reviewed: ").Append(p.Reviewed ? "true" : "false").Append('\n');
        b.Append(CultureInfo.InvariantCulture, $"seconds: {p.Seconds}\n");
        b.Append(p.Priced ? string.Create(CultureInfo.InvariantCulture, $"usd: {p.Usd:0.00}\n") : "usd: " + UnknownUsd + "\n"); // review F-03
        b.Append("---\n# About this project\n\n").Append(Intro).Append('\n');
        Section(b, WhatItIs, p.WhatItIs);
        Section(b, Layout, p.Layout);
        var build = string.Concat(p.Steps.Select(s => $"- {s.Label}: {s.Command}\n"));
        Section(b, Build, build + (p.BuildNotes.Length > 0 ? (build.Length > 0 ? "\n" : "") + p.BuildNotes : ""));
        Section(b, Conventions, p.Conventions);
        Section(b, Commands, string.Concat(p.Commands.Select(c => $"- {c}\n")));
        if (p.Notes.Count > 0)
            Section(b, Notes, NotesLead + "\n" + string.Concat(p.Notes.Select(n => n.Holds.Length > 0 ? $"- {n.Path}: {n.Holds}\n" : $"- {n.Path}\n")));
        if (p.Question is { } q)
        {
            var options = q.Options.Select((o, i) => $"- {o}{(i == q.Recommended ? RecommendedMark : "")}\n");
            Section(b, Question, q.Text + "\n\n" + string.Concat(options));
        }
        if (p.Decided.Count > 0)
            Section(b, Decided, string.Concat(p.Decided.Select(d => $"- {d}\n")));
        return b.ToString();
    }

    private static void Section(StringBuilder b, string title, string text)
    {
        if (text.Trim().Length == 0)
            return;
        b.Append("\n## ").Append(title).Append('\n').Append(text.Trim().ReplaceLineEndings("\n")).Append('\n');
    }

    public static Result<ProjectProfile, DeliveryError> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parsed = FrontMatter.Parse(text);
        if (!parsed.TryGetValue(out var doc))
            return Bad(parsed.Error.Detail);
        var version = doc.RequireString("profile");
        var commit = doc.RequireString("analyzed_commit");
        var at = doc.RequireString("analyzed_at");
        if (!version.IsSuccess || version.Value != "1")
            return Bad("`profile` must be 1");
        if (!commit.IsSuccess || !at.IsSuccess
            || !DateTimeOffset.TryParse(at.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when))
            return Bad("`analyzed_commit` and `analyzed_at` are needed");
        var sections = MarkdownSections.Split(doc.Body);
        if (!sections.TryGetValue(WhatItIs, out var what) || what.Length == 0)
            return Bad($"the `{WhatItIs}` section is missing");
        var focus = doc.RequireString("focus");
        var (steps, notes) = BuildLines(Get(sections, Build));
        return new ProjectProfile
        {
            AnalyzedCommit = commit.Value,
            AnalyzedAt = when,
            Files = Int(doc.RequireString("files")),
            Focus = focus.IsSuccess ? focus.Value : null,
            Reviewed = doc.RequireString("reviewed") is { IsSuccess: true } r && r.Value == "true",
            Seconds = Int(doc.RequireString("seconds")),
            Usd = doc.RequireString("usd") is { IsSuccess: true } u
                  && decimal.TryParse(u.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var usd) ? usd : 0m,
            Priced = doc.RequireString("usd") is not { IsSuccess: true, Value: UnknownUsd },
            WhatItIs = what,
            Layout = Get(sections, Layout),
            Steps = steps,
            BuildNotes = notes,
            Conventions = Get(sections, Conventions),
            Commands = Items(Get(sections, Commands)),
            Notes = Items(Get(sections, Notes)).Select(Note).ToList(),
            Question = OpenQuestion(Get(sections, Question)),
            Decided = Items(Get(sections, Decided)),
        };
    }

    /// <summary>Reads the profile file: null when there is none, else the profile or its coded problem.</summary>
    public static Result<ProjectProfile?, DeliveryError> Read(DeliveryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var read = AtomicFile.Read(paths.ProfileFile);
        if (!read.TryGetValue(out var file))
            return read.Error;
        if (!file.Exists)
            return Result.Ok<ProjectProfile?, DeliveryError>(null);
        var parsed = Parse(Encoding.UTF8.GetString(file.Bytes));
        return parsed.TryGetValue(out var profile)
            ? Result.Ok<ProjectProfile?, DeliveryError>(profile)
            : Result.Fail<ProjectProfile?, DeliveryError>(parsed.Error);
    }

    /// <summary>
    /// "Looks right": rereads the file, marks it reviewed with the chosen answer (<see cref="ProjectProfile.Approve"/>) and
    /// writes it back only if it did not change in between (compare and swap). The approved profile, or the coded problem.
    /// </summary>
    public static Result<ProjectProfile, DeliveryError> Approve(DeliveryPaths paths, int? answer)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var read = AtomicFile.Read(paths.ProfileFile);
        if (!read.TryGetValue(out var file))
            return read.Error;
        if (!file.Exists)
            return new DeliveryError(IntakeCodes.ProfileUnreadable, "the profile file is gone");
        var parsed = Parse(Encoding.UTF8.GetString(file.Bytes));
        if (!parsed.TryGetValue(out var profile))
            return parsed.Error;
        var approved = profile.Approve(answer);
        var written = AtomicFile.Write(paths.ProfileFile, approved.Bytes(), file.Hash);
        return written.IsSuccess ? approved : Result.Fail<ProjectProfile, DeliveryError>(written.Error);
    }

    /// <summary>The steps (<c>- Label: command</c>) and the plain lines under them.</summary>
    private static (List<ProfileStep> Steps, string Notes) BuildLines(string section)
    {
        var steps = new List<ProfileStep>();
        var notes = new List<string>();
        foreach (var line in section.Split('\n'))
        {
            var colon = line.StartsWith("- ", StringComparison.Ordinal) ? line.IndexOf(": ", 2, StringComparison.Ordinal) : -1;
            if (colon > 2)
                steps.Add(new ProfileStep(line[2..colon].Trim(), line[(colon + 2)..].Trim()));
            else
                notes.Add(line);
        }
        return (steps, string.Join('\n', notes).Trim());
    }

    private static ProfileNote Note(string item)
    {
        var colon = item.IndexOf(": ", StringComparison.Ordinal);
        return colon > 0 ? new ProfileNote(item[..colon].Trim(), item[(colon + 2)..].Trim()) : new ProfileNote(item.Trim(), "");
    }

    private static ProfileQuestion? OpenQuestion(string section)
    {
        if (section.Length == 0)
            return null;
        var lines = section.Split('\n');
        var text = string.Join(' ', lines.TakeWhile(l => !l.StartsWith("- ", StringComparison.Ordinal)).Select(l => l.Trim()).Where(l => l.Length > 0));
        var raw = Items(section);
        var options = raw.Select(o => o.EndsWith(RecommendedMark, StringComparison.Ordinal) ? o[..^RecommendedMark.Length] : o).ToList();
        var recommended = Math.Max(0, raw.ToList().FindIndex(o => o.EndsWith(RecommendedMark, StringComparison.Ordinal)));
        return text.Length == 0 || options.Count < 2 ? null : new ProfileQuestion(text, options, recommended);
    }

    private static List<string> Items(string section) =>
        section.Split('\n').Where(l => l.StartsWith("- ", StringComparison.Ordinal)).Select(l => l[2..].Trim()).Where(l => l.Length > 0).ToList();

    private static string Get(IReadOnlyDictionary<string, string> sections, string title) => sections.TryGetValue(title, out var s) ? s : "";

    private static int Int(Result<string, DeliveryError> value) =>
        value.IsSuccess && int.TryParse(value.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static DeliveryError Bad(string detail) => new(IntakeCodes.ProfileUnreadable, detail);
}

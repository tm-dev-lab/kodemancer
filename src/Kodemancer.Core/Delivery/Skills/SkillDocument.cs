using System.Text;
using System.Text.Json;

namespace Kodemancer.Core.Delivery.Skills;

/// <summary>M3-22k: the session a skill guides: the one that writes the code, or the one that judges it.</summary>
public enum SkillRole
{
    Builder,
    Reviewer,
}

/// <summary>
/// M3-22k: a <c>SKILL.md</c>: front matter (<c>name</c>, <c>role</c>, <c>description</c>, and in a draft that improves a project
/// skill the app's <c>replaces</c>, the SHA-256 of the project file the planner saw) and the guidance body. The app renders
/// the front matter from validated fields; the model writes only the body. A file without front matter is a skill written
/// before M3-22k: a builder skill with no description, its whole text the body (migration).
/// </summary>
public sealed record SkillDocument(string Name, SkillRole Role, string Description, string Body, string? Replaces = null)
{
    public const string FileName = "SKILL.md";
    public const int MaxDescription = 200;

    /// <summary>RPL-055: a skill stays small (about 2 KiB); a body over this is refused at write, so no session gets it cut.</summary>
    public const int MaxBodyBytes = Executor.ExecutorBrief.SkillBytes;

    private static readonly JsonSerializerOptions Quoted = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string RoleCode(SkillRole role) => role == SkillRole.Reviewer ? "reviewer" : "builder";

    public static SkillRole? ParseRole(string? code) => code?.Trim() switch
    {
        "builder" => SkillRole.Builder,
        "reviewer" => SkillRole.Reviewer,
        _ => null,
    };

    /// <summary>Lenient read of a file on disk: never fails; an unreadable header reads as a legacy builder skill.</summary>
    public static SkillDocument Read(string name, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parsed = FrontMatter.Parse(text);
        if (!parsed.TryGetValue(out var doc))
            return new SkillDocument(name, SkillRole.Builder, "", text);
        return new SkillDocument(name, ParseRole(doc.OptionalString("role")) ?? SkillRole.Builder,
            OneLine(doc.OptionalString("description") ?? ""), doc.Body.TrimStart('\n'), doc.OptionalString("replaces"));
    }

    /// <summary>The file text. <paramref name="withReplaces"/> keeps the draft-only <c>replaces</c> line.</summary>
    public string Render(bool withReplaces = true)
    {
        var b = new StringBuilder("---\n");
        b.Append("name: ").Append(Name).Append('\n');
        b.Append("role: ").Append(RoleCode(Role)).Append('\n');
        b.Append("description: ").Append(JsonSerializer.Serialize(Description, Quoted)).Append('\n');
        if (withReplaces && Replaces is { } hash)
            b.Append("replaces: ").Append(hash).Append('\n');
        b.Append("---\n").Append(Body.Trim()).Append('\n');
        return b.ToString();
    }

    /// <summary>
    /// The approved bytes of a draft: the draft without its <c>replaces</c> line (which only guards the promotion). A legacy file,
    /// or one whose header does not parse, is kept byte for byte.
    /// </summary>
    public static byte[] Approved(byte[] draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var text = Encoding.UTF8.GetString(draft);
        var lines = text.Split('\n');
        if (lines.Length < 2 || lines[0].TrimEnd('\r') != "---")
            return draft;
        var end = Array.FindIndex(lines, 1, l => l.TrimEnd('\r') is "---" or "...");
        if (end < 0)
            return draft;
        var kept = lines.Where((l, i) => i == 0 || i >= end || !l.StartsWith("replaces:", StringComparison.Ordinal));
        return Encoding.UTF8.GetBytes(string.Join('\n', kept));
    }

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();
}

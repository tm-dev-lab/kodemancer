using System.Text;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Skills;

/// <summary>
/// M3-22k: a project skill on disk: its role and one-line description, the SHA-256 of its bytes, and whether those bytes are the
/// ones last approved with a plan (<see cref="ProjectSkills.Ledger"/>); false for a file written or edited outside a plan.
/// </summary>
public sealed record ProjectSkill(string Name, SkillRole Role, string Description, string Hash, bool Approved);

/// <summary>The approved hash per project skill (<c>state/project.skills.json</c>).</summary>
public sealed record SkillLedger(IReadOnlyDictionary<string, string> Skills)
{
    public static readonly SkillLedger Empty = new(new Dictionary<string, string>(StringComparer.Ordinal));
}

/// <summary>
/// M3-22k: the project's skills (<c>.kodemancer/skills/</c>): listed for the planner's snapshot (bounded), read without following
/// links, and the ledger of approved hashes that tells an approved file from one changed outside a plan.
/// </summary>
public static class ProjectSkills
{
    /// <summary>How many skill folders are read at most (in name order); the snapshot lists fewer.</summary>
    public const int MaxRead = 64;
    public const int MaxListed = 20;
    public const int BriefBytes = 2 * 1024;

    /// <summary>The project's skills in name order: valid ids only, links and folders without a regular SKILL.md skipped.</summary>
    public static Result<IReadOnlyList<ProjectSkill>, DeliveryError> List(DeliveryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var ledger = LoadLedger(paths);
        if (!ledger.TryGetValue(out var approved))
            return ledger.Error;
        try
        {
            if (Linked(paths, paths.SkillsDir) || !Directory.Exists(paths.SkillsDir))
                return Result.Ok<IReadOnlyList<ProjectSkill>, DeliveryError>([]);
            var names = Directory.EnumerateDirectories(paths.SkillsDir).Select(Path.GetFileName).OfType<string>()
                .Where(DeliveryIds.IsValid).Order(StringComparer.Ordinal).Take(MaxRead).ToList();
            var skills = new List<ProjectSkill>();
            foreach (var name in names)
            {
                var read = ReadFile(paths, paths.SkillFile(name));
                if (!read.TryGetValue(out var bytes) || bytes is null)
                    continue;
                var doc = SkillDocument.Read(name, Encoding.UTF8.GetString(bytes));
                var hash = AtomicFile.Hash(bytes);
                skills.Add(new ProjectSkill(name, doc.Role, doc.Description, hash,
                    approved.Skills.TryGetValue(name, out var ok) && string.Equals(ok, hash, StringComparison.OrdinalIgnoreCase)));
            }
            return skills;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>
    /// The planner's snapshot section: name, role and one-line description per skill, at most <see cref="MaxListed"/> and
    /// <see cref="BriefBytes"/>; empty when the project has none.
    /// </summary>
    public static string Brief(string repoRoot)
    {
        var listed = List(new DeliveryPaths(repoRoot));
        if (!listed.TryGetValue(out var skills))
            return $"\n## Project skills\n- could not be read: {listed.Error.Code}\n";
        if (skills.Count == 0)
            return "";
        var b = new StringBuilder("\n## Project skills (.kodemancer/skills/<name>/SKILL.md; reuse one by listing its name in a task's skills, or improve it by proposing it again under the same name)\n");
        var shown = 0;
        foreach (var s in skills.Take(MaxListed))
        {
            var description = s.Description.Length > 160 ? s.Description[..160] + "..." : s.Description;
            var line = $"- {s.Name} ({SkillDocument.RoleCode(s.Role)}): {(description.Length == 0 ? "no description" : description)}"
                + (s.Approved ? "" : " [changed outside a plan, not approved]") + "\n";
            if (Encoding.UTF8.GetByteCount(b.ToString()) + Encoding.UTF8.GetByteCount(line) > BriefBytes)
                break;
            b.Append(line);
            shown++;
        }
        if (shown < skills.Count)
            b.Append(System.Globalization.CultureInfo.InvariantCulture, $"- ({skills.Count - shown} more not listed; list_dir .kodemancer/skills)\n");
        return b.ToString();
    }

    public static Result<SkillLedger, DeliveryError> LoadLedger(DeliveryPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var read = AtomicFile.Read(paths.SkillLedgerFile);
        if (!read.TryGetValue(out var file))
            return read.Error;
        if (!file.Exists)
            return SkillLedger.Empty;
        var parsed = DeliveryJson.Deserialize<SkillLedger>(file.Bytes);
        return parsed.TryGetValue(out var ledger)
            ? new SkillLedger(new Dictionary<string, string>(ledger.Skills, StringComparer.Ordinal))
            : parsed.Error;
    }

    /// <summary>Records <paramref name="approved"/> (name to hash) in the ledger, compare-before-write (DLV-005).</summary>
    public static DeliveryError? Record(DeliveryPaths paths, IReadOnlyDictionary<string, string> approved)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(approved);
        if (approved.Count == 0)
            return null;
        var read = AtomicFile.Read(paths.SkillLedgerFile);
        if (!read.TryGetValue(out var file))
            return read.Error;
        var current = file.Exists && DeliveryJson.Deserialize<SkillLedger>(file.Bytes).TryGetValue(out var l) ? l.Skills : SkillLedger.Empty.Skills;
        var next = new SortedDictionary<string, string>(current.ToDictionary(), StringComparer.Ordinal);
        foreach (var (name, hash) in approved)
            next[name] = hash;
        Directory.CreateDirectory(paths.StateDir);
        var written = AtomicFile.Write(paths.SkillLedgerFile, DeliveryJson.Serialize(new SkillLedger(next)), file.Hash);
        return written.IsSuccess ? null : written.Error;
    }

    /// <summary>
    /// The bytes of <paramref name="full"/> (null when absent). A link on the way from <c>.kodemancer</c> down, or a file that is
    /// not regular, is refused: a skill is never read through a link.
    /// </summary>
    public static Result<byte[]?, DeliveryError> ReadFile(DeliveryPaths paths, string full)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (Linked(paths, full))
            return new DeliveryError(SkillCodes.PathRefused, $"`{Relative(paths, full)}` is a link or under one; skills are never read through links");
        var kind = FileKind.Of(full);
        if (kind == EntryKind.Missing)
            return Result.Ok<byte[]?, DeliveryError>(null);
        if (kind != EntryKind.Regular)
            return new DeliveryError(SkillCodes.PathRefused, $"`{Relative(paths, full)}` is not a regular file");
        var read = AtomicFile.Read(full);
        return read.TryGetValue(out var file) ? (file.Exists ? file.Bytes : null) : read.Error;
    }

    /// <summary>True when <paramref name="full"/> or a folder between <c>.kodemancer</c> and it is a link.</summary>
    public static bool Linked(DeliveryPaths paths, string full)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var root = Path.GetFullPath(paths.Root);
        var target = Path.GetFullPath(full);
        if (!target.StartsWith(root, StringComparison.Ordinal))
            return true;
        for (var at = target; at.Length >= root.Length; at = Path.GetDirectoryName(at) ?? "")
        {
            if (FileKind.Of(at) == EntryKind.Link)
                return true;
            if (at.Length == root.Length)
                break;
        }
        return false;
    }

    public static string Relative(DeliveryPaths paths, string full) =>
        Path.GetRelativePath(Path.GetDirectoryName(paths.Root)!, full).Replace('\\', '/');
}

/// <summary>M3-22k: stable codes of the skill checks.</summary>
public static class SkillCodes
{
    /// <summary>A task names a skill the plan does not propose and the project does not have.</summary>
    public const string Missing = "skill_missing";

    /// <summary>The project skill a plan improves changed since the planner read it: approving would overwrite that change.</summary>
    public const string ChangedOnDisk = "skill_changed_on_disk";

    /// <summary>A reused project skill was written or changed outside a plan; approving the plan approves its current text.</summary>
    public const string EditedOutsidePlan = "skill_edited_outside_plan";

    /// <summary>A skill name differs from an existing project skill only by case.</summary>
    public const string NameClash = "skill_name_clash";

    public const string PathRefused = "skill_path_refused";

    /// <summary>A skill's body is over <see cref="SkillDocument.MaxBodyBytes"/> (a hand-written project skill): sessions get it cut.</summary>
    public const string TooLarge = "skill_too_large";
}

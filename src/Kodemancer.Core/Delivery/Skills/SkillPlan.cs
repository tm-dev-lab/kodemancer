using System.Text;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery.Skills;

/// <summary>M3-22k: what a plan does with a skill its tasks name.</summary>
public enum SkillChange
{
    /// <summary>Proposed by the plan; the project has none by that name.</summary>
    New,

    /// <summary>Proposed by the plan as an improvement of the project skill of that name.</summary>
    Changed,

    /// <summary>The project skill as it is (or the plan's copy is identical to it).</summary>
    Reused,

    /// <summary>Neither proposed nor in the project: a plan error.</summary>
    Missing,
}

/// <summary>
/// M3-22k: one skill of a plan. <see cref="Approved"/> holds the bytes approval binds (DLV-005), <see cref="Promote"/> says the
/// project copy is written at approval; the hashes are those of the files read now (null: absent), for compare-before-write.
/// </summary>
public sealed record PlannedSkill(string Name, SkillRole Role, string Description, SkillChange Change, bool EditedOutsidePlan)
{
    public byte[]? Approved { get; init; }

    public bool Promote { get; init; }

    public string? DraftHash { get; init; }

    public string? ProjectHash { get; init; }

    public string? ApprovedHash => Approved is null ? null : AtomicFile.Hash(Approved);
}

public sealed record SkillPlanResult(IReadOnlyList<PlannedSkill> Skills, IReadOnlyList<PlanIssue> Errors, IReadOnlyList<PlanIssue> Warnings)
{
    /// <summary>The report with the skill checks' errors and warnings added.</summary>
    public PlanReport AddTo(PlanReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return Errors.Count == 0 && Warnings.Count == 0 ? report : report with { Errors = [.. report.Errors, .. Errors], Warnings = [.. report.Warnings, .. Warnings] };
    }
}

/// <summary>
/// M3-22k: the skills of a plan against the project. The planner writes proposals only into its spec folder (never the project
/// folder); approval binds the exact bytes of every skill the tasks use (a reused project skill is copied into the spec folder,
/// so a spec's sessions read the bytes approved for it, whatever a later plan does to the project copy), and writes the project
/// copy of a new or changed skill. A change never silently replaces a project file edited since the planner read it: the draft
/// carries that file's hash (<see cref="SkillDocument.Replaces"/>), and a mismatch is <see cref="SkillCodes.ChangedOnDisk"/>.
/// </summary>
public static class SkillPlan
{
    /// <param name="promote">First approval (and the planner's checks): changes are judged against the project copy. False for a
    /// re-approval, which approves the spec's own copies as they are and never touches the project folder.</param>
    public static SkillPlanResult Resolve(DeliveryPaths paths, string specId, IEnumerable<TaskDocument> tasks, bool promote)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(tasks);
        var errors = new List<PlanIssue>();
        var warnings = new List<PlanIssue>();
        var skills = new List<PlannedSkill>();
        var ledger = ProjectSkills.LoadLedger(paths);
        if (!ledger.TryGetValue(out var approvedHashes))
        {
            warnings.Add(new(ledger.Error.Code, "the approved skills record cannot be read: " + ledger.Error.Detail));
            approvedHashes = SkillLedger.Empty;
        }
        var existing = ProjectNames(paths);
        var first = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var task in tasks)
        {
            foreach (var name in task.Skills)
                first.TryAdd(name, task.Id);
        }
        foreach (var (name, taskId) in first)
        {
            if (!DeliveryIds.IsValid(name))
            {
                errors.Add(new(DeliveryCodes.InvalidId, $"skill name `{name}` is not valid (letters, digits, - and _)", taskId));
                continue;
            }
            if (existing.FirstOrDefault(e => string.Equals(e, name, StringComparison.OrdinalIgnoreCase) && !string.Equals(e, name, StringComparison.Ordinal)) is { } other)
            {
                errors.Add(new(SkillCodes.NameClash, $"skill `{name}` differs only by case from the project skill `{other}`; use `{other}`", taskId));
                continue;
            }
            var draft = ProjectSkills.ReadFile(paths, paths.SpecSkillFile(specId, name));
            var project = ProjectSkills.ReadFile(paths, paths.SkillFile(name));
            if (!draft.TryGetValue(out var draftBytes) || !project.TryGetValue(out var projectBytes))
            {
                var e = draft.IsSuccess ? project.Error : draft.Error;
                errors.Add(new(e.Code, $"skill `{name}`: {e.Detail}", taskId));
                continue;
            }
            var projectHash = projectBytes is null ? null : AtomicFile.Hash(projectBytes);
            var edited = projectHash is not null
                && !(approvedHashes.Skills.TryGetValue(name, out var known) && string.Equals(known, projectHash, StringComparison.OrdinalIgnoreCase));
            if (draftBytes is null && projectBytes is null)
            {
                // A re-approval keeps the rule from before M3-22k (a named skill without a file is left out), so an older plan
                // that names one can still be revised; a new plan must name skills that exist.
                if (promote)
                    errors.Add(new(SkillCodes.Missing, $"skill `{name}` is not proposed in the plan and the project has no such skill", taskId));
                skills.Add(new(name, SkillRole.Builder, "", SkillChange.Missing, false));
                continue;
            }
            var approved = draftBytes is null ? projectBytes! : SkillDocument.Approved(draftBytes);
            var doc = SkillDocument.Read(name, Encoding.UTF8.GetString(approved));
            var change = draftBytes is null ? SkillChange.Reused
                : projectBytes is null ? SkillChange.New
                : approved.AsSpan().SequenceEqual(projectBytes) ? SkillChange.Reused
                : SkillChange.Changed;
            if (promote && change == SkillChange.Changed)
            {
                var replaces = SkillDocument.Read(name, Encoding.UTF8.GetString(draftBytes!)).Replaces;
                if (!string.Equals(replaces, projectHash, StringComparison.OrdinalIgnoreCase))
                    errors.Add(new(SkillCodes.ChangedOnDisk,
                        $"the project skill `{name}` changed since the plan was written; approving would replace that change, so plan again", taskId));
            }
            // Review F-01: a project file written or changed outside a plan is never used or replaced without a person (Autonomous
            // waits on this warning): reused, approving approves its text; improved, approving replaces the person's text.
            var outside = edited && change is SkillChange.Reused or SkillChange.Changed;
            if (outside)
                warnings.Add(new(SkillCodes.EditedOutsidePlan, change == SkillChange.Reused
                    ? $"the project skill `{name}` was written or changed outside a plan; approving this plan approves its current text"
                    : $"the project skill `{name}` was written or changed outside a plan; approving this plan replaces that text", taskId));
            if (Encoding.UTF8.GetByteCount(doc.Body.Trim()) > SkillDocument.MaxBodyBytes)
                warnings.Add(new(SkillCodes.TooLarge,
                    $"skill `{name}` is over {SkillDocument.MaxBodyBytes / 1024} KiB; its sessions get it cut (RPL-055)", taskId));
            skills.Add(new(name, doc.Role, doc.Description, change, outside)
            {
                Approved = approved,
                Promote = promote && change is SkillChange.New or SkillChange.Changed,
                DraftHash = draftBytes is null ? null : AtomicFile.Hash(draftBytes),
                ProjectHash = projectHash,
            });
        }
        return new SkillPlanResult(skills, errors, warnings);
    }

    /// <summary>
    /// After the approval commit: the project copy of each promoted skill first, then the spec's copy of every skill set to the
    /// approved bytes (so a rerun after a crash finds them equal), then, on a first approval, the ledger. Compare-before-write
    /// against the hashes <see cref="Resolve"/> read (DLV-005): a file changed in between is <c>external_edit</c>, never overwritten.
    /// </summary>
    public static DeliveryError? Apply(DeliveryPaths paths, string specId, IReadOnlyList<PlannedSkill> skills, bool recordApproval)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(skills);
        foreach (var s in skills.Where(s => s.Approved is not null))
        {
            if (s.Promote && s.ProjectHash != s.ApprovedHash && Write(paths, paths.SkillFile(s.Name), s.Approved!, s.ProjectHash) is { } notPromoted)
                return notPromoted;
            if (s.DraftHash != s.ApprovedHash && Write(paths, paths.SpecSkillFile(specId, s.Name), s.Approved!, s.DraftHash) is { } notCopied)
                return notCopied;
        }
        return recordApproval
            ? ProjectSkills.Record(paths, skills.Where(s => s.ApprovedHash is not null).ToDictionary(s => s.Name, s => s.ApprovedHash!, StringComparer.Ordinal))
            : null;
    }

    /// <summary>The approval hash of every skill (DLV-005), as saved in the spec's state.</summary>
    public static IReadOnlyDictionary<string, string> Hashes(IReadOnlyList<PlannedSkill> skills) =>
        skills.Where(s => s.ApprovedHash is not null).ToDictionary(s => s.Name, s => s.ApprovedHash!, StringComparer.Ordinal);

    /// <summary>
    /// M3-22k, DLV-005: why the skills a task uses are not the approved ones; pure. Null for a spec approved before M3-22k (no record: its skills keep working unchecked). Otherwise every skill the
    /// task names, and every skill handed to it, must be present with its approved hash; a skill named but absent and never
    /// approved is left out, as before.
    /// </summary>
    public static string? Drift(IReadOnlyDictionary<string, string>? approved, IEnumerable<string> named, IReadOnlyList<TaskSkill> present)
    {
        ArgumentNullException.ThrowIfNull(named);
        ArgumentNullException.ThrowIfNull(present);
        if (approved is null)
            return null;
        foreach (var name in named.Concat(present.Select(p => p.Name)).Distinct(StringComparer.Ordinal))
        {
            var read = present.FirstOrDefault(p => p.Name == name);
            var hash = approved.TryGetValue(name, out var h) ? h : null;
            if (read is null && hash is null)
                continue;
            if (read is null)
                return $"the skill `{name}` was removed after approval; approve the plan again";
            if (hash is null)
                return $"the skill `{name}` was never approved; approve the plan again";
            if (!string.Equals(hash, read.Hash, StringComparison.OrdinalIgnoreCase))
                return $"the skill `{name}` changed after approval; approve it again";
        }
        return null;
    }

    /// <summary>The repository-relative path of a spec's copy of a skill (the approval commit's).</summary>
    public static string CommitPath(string specId, string name) =>
        $"{DeliveryPaths.FolderName}/specs/{specId}/skills/{name}/{SkillDocument.FileName}";

    private static DeliveryError? Write(DeliveryPaths paths, string full, byte[] bytes, string? expected)
    {
        if (ProjectSkills.Linked(paths, full))
            return new DeliveryError(SkillCodes.PathRefused, $"`{ProjectSkills.Relative(paths, full)}` is a link or under one; not written");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
        var written = AtomicFile.Write(full, bytes, expected);
        return written.IsSuccess ? null : written.Error;
    }

    private static List<string> ProjectNames(DeliveryPaths paths)
    {
        try
        {
            return Directory.Exists(paths.SkillsDir) && !ProjectSkills.Linked(paths, paths.SkillsDir)
                ? Directory.EnumerateDirectories(paths.SkillsDir).Select(Path.GetFileName).OfType<string>().ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

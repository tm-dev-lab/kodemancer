using Kodemancer.Core.Models;

namespace Kodemancer.Core.Delivery;

/// <summary>
/// Layout of delivery files in the user's repository (BLUEPRINT principle 3):
/// <c>.kodemancer/specs/&lt;spec&gt;/spec.md</c>, <c>.kodemancer/specs/&lt;spec&gt;/tasks/&lt;task&gt;.md</c>, and the
/// orchestrator-only <c>.kodemancer/state/</c> (state JSON, spend JSONL, run lock), which is never committed.
/// Ids must be valid (DLV-007); an invalid id here is a programming error and throws.
/// </summary>
public sealed class DeliveryPaths
{
    public const string FolderName = ".kodemancer";
    /// <summary>
    /// <c>state/</c> and <c>logs/</c> never reach Git. <c>specs/</c> (M2-19 review F-01): the planner's spec folder sits
    /// untracked in the user's checkout while the integration branch commits the same paths, and Git refuses to merge or
    /// switch over an untracked file unless it is ignored. Ignoring only affects untracked copies: once merged, the spec
    /// folder is tracked like any file. The hand-off checks the copies are identical first, so nothing edited is replaced.
    /// </summary>
    public const string GitIgnoreContent = "state/\nlogs/\nspecs/\n";

    /// <summary>The content written before M2-19; an exact copy is upgraded to <see cref="GitIgnoreContent"/>.</summary>
    public const string LegacyGitIgnoreContent = "state/\nlogs/\n";

    public DeliveryPaths(string repoRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        Root = Path.Combine(Path.GetFullPath(repoRoot), FolderName);
    }

    public string Root { get; }

    public string StateDir => Path.Combine(Root, "state");

    public string GitIgnore => Path.Combine(Root, ".gitignore");

    public string SpecDir(string specId) => Path.Combine(Root, "specs", DeliveryIds.Require(specId, nameof(specId)));

    public string SpecFile(string specId) => Path.Combine(SpecDir(specId), "spec.md");

    public string TasksDir(string specId) => Path.Combine(SpecDir(specId), "tasks");

    public string TaskFile(string specId, string taskId) =>
        Path.Combine(TasksDir(specId), DeliveryIds.Require(taskId, nameof(taskId)) + ".md");

    /// <summary>
    /// M3-22k: the project's approved skills (<c>.kodemancer/skills/&lt;name&gt;/SKILL.md</c>). Not ignored and never committed by
    /// the app (like <see cref="ProfileFile"/>): the person decides. Written only when a plan that adds or changes one is approved.
    /// </summary>
    public string SkillsDir => Path.Combine(Root, "skills");

    public string SkillFile(string name) => Path.Combine(SkillsDir, DeliveryIds.Require(name, nameof(name)), Skills.SkillDocument.FileName);

    /// <summary>M3-22k: a spec's own copy of a skill, the planner's draft and, once approved, the bytes the spec's sessions read.</summary>
    public string SpecSkillFile(string specId, string name) =>
        Path.Combine(SpecDir(specId), "skills", DeliveryIds.Require(name, nameof(name)), Skills.SkillDocument.FileName);

    /// <summary>M3-22k: the hash each project skill was last approved with (dotted, so no spec id can be it).</summary>
    public string SkillLedgerFile => Path.Combine(StateDir, "project.skills.json");

    public string StateFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".json");

    /// <summary>M3-27: where each run of the spec records the price source of its models.</summary>
    public string PriceFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".prices.jsonl");

    public string SpendFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".spend.jsonl");

    /// <summary>M2-16 planner progress (RPL-036), resumed by the next planning session.</summary>
    public string PlannerFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".planner.json");

    /// <summary>M3-33: the planning of a fix for a held feature (<c>state/&lt;spec&gt;.fixplan.json</c>); its dot keeps it out of every spec-id listing.</summary>
    public string FixPlanFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".fixplan.json");

    /// <summary>
    /// M3-08: the persisted queue order (<c>state/project.queue.json</c>). Dotted like <c>project.runlock</c>: spec ids
    /// cannot contain a dot (<see cref="DeliveryIds"/>), so no spec's state file can be this file, and state listings
    /// that keep only valid ids skip it (review F-01: <c>queue.json</c> collided with a spec named <c>queue</c>).
    /// </summary>
    public string QueueFile => Path.Combine(StateDir, "project.queue.json");

    /// <summary>
    /// M3-23: the project profile the analysis writes (<c>.kodemancer/project.md</c>): readable, not ignored, never committed
    /// by the app (the user decides). The planner reads it for every feature.
    /// </summary>
    public string ProfileFile => Path.Combine(Root, "project.md");

    /// <summary>M3-23: the analysis' own progress (dotted like <see cref="QueueFile"/>, so no spec id can be it).</summary>
    public string IntakeFile => Path.Combine(StateDir, "project.intake.json");

    /// <summary>M3-23: what the analysis spent, one line per model call (the spend log format).</summary>
    public string IntakeSpendFile => Path.Combine(StateDir, "project.intake.spend.jsonl");

    public string LockFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".lock");

    /// <summary>
    /// Writes <c>.kodemancer/.gitignore</c> (<see cref="GitIgnoreContent"/>) if missing, or over an exact copy of the
    /// app's earlier content (<see cref="LegacyGitIgnoreContent"/>); any other content is the user's and is kept. True when written.
    /// </summary>
    public Result<bool, DeliveryError> EnsureGitIgnore()
    {
        try
        {
            Directory.CreateDirectory(Root);
            using var fs = new FileStream(GitIgnore, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            fs.Write(System.Text.Encoding.UTF8.GetBytes(GitIgnoreContent));
            return true;
        }
        catch (IOException) when (File.Exists(GitIgnore))
        {
            return UpgradeLegacy();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    private Result<bool, DeliveryError> UpgradeLegacy()
    {
        try
        {
            if (File.ReadAllText(GitIgnore) != LegacyGitIgnoreContent)
                return false;
            File.WriteAllText(GitIgnore, GitIgnoreContent);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }
}

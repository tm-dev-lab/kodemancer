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
    public const string GitIgnoreContent = "state/\nlogs/\n";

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

    public string StateFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".json");

    public string SpendFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".spend.jsonl");

    /// <summary>M2-16 planner progress (RPL-036), resumed by the next planning session.</summary>
    public string PlannerFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".planner.json");

    public string LockFile(string specId) => Path.Combine(StateDir, DeliveryIds.Require(specId, nameof(specId)) + ".lock");

    /// <summary>Writes <c>.kodemancer/.gitignore</c> (ignoring <c>state/</c> and <c>logs/</c>) only if missing; true when written.</summary>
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
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }
}

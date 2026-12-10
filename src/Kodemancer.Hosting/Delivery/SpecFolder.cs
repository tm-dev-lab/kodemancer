using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>
/// M2-13: a spec folder as on disk (<c>.kodemancer/specs/&lt;spec&gt;/</c>): the spec, every task file with its bytes and
/// SHA-256 (the same hash at <c>approve</c> and at <c>deliver</c>, DLV-005), and the skills each task names.
/// </summary>
public sealed record SpecFolder(string SpecId, byte[] SpecBytes, SpecDocument Spec, TaskSet Tasks, IReadOnlyList<(string FileName, byte[] Content)> TaskFiles)
{
    public static Result<SpecFolder, DeliveryError> Load(DeliveryPaths paths, string specId)
    {
        if (!DeliveryIds.IsValid(specId))
            return new DeliveryError(DeliveryCodes.InvalidId, $"spec id '{specId}' is not valid");
        try
        {
            if (!File.Exists(paths.SpecFile(specId)))
                return new DeliveryError("spec_not_found", $"no spec at {paths.SpecFile(specId)}; run `kodemancer plan` first");
            var specBytes = File.ReadAllBytes(paths.SpecFile(specId));
            var spec = SpecDocument.Parse(Encoding.UTF8.GetString(specBytes));
            if (!spec.TryGetValue(out var doc))
                return spec.Error;
            var files = Directory.Exists(paths.TasksDir(specId))
                ? Directory.GetFiles(paths.TasksDir(specId), "*.md").Order(StringComparer.Ordinal).Select(f => (Path.GetFileName(f), File.ReadAllBytes(f))).ToList()
                : [];
            var tasks = TaskSet.Parse(files.Select(f => (f.Item1, Encoding.UTF8.GetString(f.Item2))));
            return new SpecFolder(specId, specBytes, doc, tasks, files);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, e.Message);
        }
    }

    public string Hash(string taskId) => AtomicFile.Hash(TaskFiles.First(f => f.FileName == taskId + ".md").Content);

    /// <summary>
    /// The runner's input: each task, its approval-time hash and the text of its skills (missing skills are left out).
    /// An unreadable skill file is a coded error, never an exception.
    /// </summary>
    public Result<IReadOnlyList<RunTask>, DeliveryError> RunTasks(DeliveryPaths paths)
    {
        try
        {
            return Tasks.Tasks.Select(t => new RunTask(t, Hash(t.Id),
                t.Skills.Select(s => (s, Path.Combine(paths.SpecDir(SpecId), "skills", s, "SKILL.md")))
                    .Where(s => File.Exists(s.Item2)).Select(s => new TaskSkill(s.s, File.ReadAllText(s.Item2))).ToList())).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, $"a skill file cannot be read: {e.Message}");
        }
    }
}

/// <summary>Opens the target repository for a delivery command; every failure is one line for the user.</summary>
public static class DeliveryRepo
{
    public static Result<GitRepository, string> Open(HostContext host, string repo)
    {
        var full = Path.GetFullPath(repo, host.CurrentDirectory);
        var opened = GitRepository.Open(full);
        return opened.TryGetValue(out var main) ? main : Result.Fail<GitRepository, string>($"{full} is not a Git repository ({opened.Error.Code})");
    }
}

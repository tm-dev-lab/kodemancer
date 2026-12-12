using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Delivery.Skills;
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
    /// The runner's input: each task, its approval-time hash and its skills, read from the spec's own copies
    /// (<c>skills/&lt;name&gt;/SKILL.md</c>) with their role and hash (M3-22k, DLV-005). A missing skill or an invalid name is
    /// left out (the runner compares what is read with the approval); a link is never followed. An unreadable skill file is a
    /// coded error, never an exception.
    /// </summary>
    public Result<IReadOnlyList<RunTask>, DeliveryError> RunTasks(DeliveryPaths paths)
    {
        var read = new Dictionary<string, TaskSkill?>(StringComparer.Ordinal);
        foreach (var name in Tasks.Tasks.SelectMany(t => t.Skills).Distinct(StringComparer.Ordinal).Where(DeliveryIds.IsValid))
        {
            var bytes = ProjectSkills.ReadFile(paths, paths.SpecSkillFile(SpecId, name));
            if (!bytes.TryGetValue(out var content))
                return bytes.Error.Code is DeliveryCodes.IoError or DeliveryCodes.FileBusy
                    ? new DeliveryError(DeliveryCodes.IoError, $"a skill file cannot be read: {bytes.Error.Detail}")
                    : bytes.Error;
            read[name] = content is null ? null : Skill(name, content);
        }
        return Tasks.Tasks.Select(t => new RunTask(t, Hash(t.Id),
            t.Skills.Select(s => read.GetValueOrDefault(s)).OfType<TaskSkill>().ToList())).ToList();
    }

    private static TaskSkill Skill(string name, byte[] content)
    {
        var doc = SkillDocument.Read(name, Encoding.UTF8.GetString(content));
        return new TaskSkill(name, doc.Body) { Role = doc.Role, Hash = AtomicFile.Hash(content) };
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

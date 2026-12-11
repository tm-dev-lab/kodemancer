using Kodemancer.Core.Delivery;
using Kodemancer.Core.Git;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>
/// M3-23 review round 3 (F-07): a feature delivered on another computer, in a clone without its integration branch (Kodemancer
/// never pushes it). The checked-out history is the evidence (principle 3): its plan commit and every task's integration commit
/// (<see cref="GitHistory.FindIntegrationCommit"/>, full reachability, reverts honoured) reachable from HEAD. Then it is saved
/// COMPLETED as a delivered branch is (base branch unknown, no branch made); with the plan but not every task, nothing is saved
/// and a coded problem says so; with no plan commit at all it is a plain plan, waiting for approval as before. Hand-off and
/// report records are not read: they live in the ignored state folder and never reach a clone.
/// </summary>
public static partial class ProjectRebuild
{
    /// <summary>The ids of the spec folders in the checkout that hold a spec.md.</summary>
    private static List<string> SpecFolders(DeliveryPaths paths)
    {
        var specs = Path.Combine(paths.Root, "specs");
        if (!Directory.Exists(specs))
            return [];
        return Directory.EnumerateDirectories(specs).Where(d => File.Exists(Path.Combine(d, "spec.md"))).Select(Path.GetFileName)
            .OfType<string>().Where(DeliveryIds.IsValid).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>The feature saved completed from HEAD's history; null when HEAD holds no plan commit of it (a plain plan).</summary>
    private static Result<RebuiltFeature?, DeliveryError> FromHistory(GitRepository main, DeliveryPaths paths, string spec, DateTimeOffset now,
        string? replacing = null)
    {
        if (!GitBranches.HeadRef(main).TryGetValue(out var headRef) || headRef is null || !GitTreeReader.Head(main).TryGetValue(out var headSha))
            return (RebuiltFeature?)null; // detached or unborn: no branch to read the delivery from
        var plan = GitIntegrationRefs.FindReachable(main, headSha, $"plan({spec}): ");
        if (!plan.TryGetValue(out var planCommit))
            return new DeliveryError(plan.Error.Code, plan.Error.Detail);
        if (planCommit is null)
            return (RebuiltFeature?)null;
        var loaded = SpecFolder.Load(paths, spec);
        if (!loaded.TryGetValue(out var folder))
            return loaded.Error;
        var missing = folder.Tasks.Tasks.Select(t => t.Id)
            .Where(task => GitHistory.FindIntegrationCommit(main, headRef, spec, task) is not { IsSuccess: true, Value: not null }).ToList();
        if (folder.Tasks.Tasks.Count == 0 || missing.Count > 0)
            return new DeliveryError(RebuildCodes.PartlyIntegrated,
                $"`{spec}`: {headRef} holds its plan commit {planCommit[..8]} but no integration commit of {(missing.Count == 0 ? "any task" : string.Join(", ", missing))}");
        var saved = SaveState(main, paths, spec, folder, planCommit, headSha, headRef, delivered: true, now, replacing: replacing);
        return saved.TryGetValue(out var feature) ? feature : saved.Error;
    }
}

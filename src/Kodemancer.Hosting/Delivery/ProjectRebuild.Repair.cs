using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>Stable codes of the damaged-state repair (M3-36).</summary>
public static class RepairCodes
{
    /// <summary>A damaged state file whose feature Git holds no trace of: the file is put back as it was (nothing is guessed).</summary>
    public const string NothingInGit = "state_damaged_nothing_in_git";
}

/// <summary>
/// M3-36 (audit B16d: the app resolves it itself): a feature's state file that is damaged (not JSON, or JSON the state
/// store refuses) is rebuilt from Git with M3-23's machinery instead of stopping the Board with "this feature can't be shown".
/// Under the feature's run lock (a run in progress is never raced), the file is copied aside (<c>&lt;file&gt;.damaged-&lt;time&gt;</c>,
/// kept), then the feature is rebuilt over it in one atomic write: from its integration branch when there is one, else from the
/// checked-out history (delivered, or partly integrated: then the integration branch is made at HEAD and the rest still runs).
/// When Git holds nothing of the feature, the file is left as it was and no copy is kept. Left alone: a file that cannot be read (locked, no access),
/// and one written by a newer Kodemancer (its version is not this app's: not damage). Nothing is pushed or rewritten; the only
/// ref written is a new local integration branch (created from absent, never moved).
/// </summary>
public static partial class ProjectRebuild
{
    private const string Stamp = "yyyyMMdd'T'HHmmssfff'Z'";

    /// <summary>Every damaged state file of the project, rebuilt from Git where Git holds the feature.</summary>
    public static RebuildReport RepairDamaged(string root, DateTimeOffset now, IProcessProbe? probe = null)
    {
        var paths = new DeliveryPaths(root);
        if (!Directory.Exists(paths.StateDir))
            return RebuildReport.None;
        var damaged = Directory.EnumerateFiles(paths.StateDir, "*.json").Select(f => Path.GetFileName(f)[..^".json".Length])
            .Where(id => DeliveryIds.IsValid(id) && IsDamaged(paths, id)).Order(StringComparer.Ordinal).ToList();
        if (damaged.Count == 0)
            return RebuildReport.None;
        var opened = GitRepository.Open(root);
        if (!opened.TryGetValue(out var main))
            return new RebuildReport(0, [], [new(opened.Error.Code, opened.Error.Detail)]);
        using (main)
        {
            var (delivered, rebuilt, problems) = (0, new List<RebuiltFeature>(), new List<DeliveryError>());
            foreach (var spec in damaged)
            {
                var lockTaken = RunLock.Acquire(paths.LockFile(spec), probe ?? new SystemProcessProbe());
                if (!lockTaken.TryGetValue(out var held))
                    continue; // a run holds it: left as it is, the Board says so as before
                using (held)
                {
                    var one = Guarded(() => RepairOne(main, paths, spec, now));
                    if (!one.TryGetValue(out var feature))
                        problems.Add(one.Error);
                    else if (feature is { Delivered: true })
                        delivered++;
                    else if (feature is not null)
                        rebuilt.Add(feature);
                }
            }
            return new RebuildReport(delivered, rebuilt, problems);
        }
    }

    private static Result<RebuiltFeature?, DeliveryError> Guarded(Func<Result<RebuiltFeature?, DeliveryError>> repair)
    {
        try
        {
            return repair();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DeliveryError(DeliveryCodes.IoError, ex.Message);
        }
    }

    /// <summary>Damaged: the store refuses it and it is not a newer app's file nor one that cannot be read.</summary>
    private static bool IsDamaged(DeliveryPaths paths, string spec)
    {
        var loaded = new StateStore(paths).Load(spec);
        if (loaded.IsSuccess || loaded.Error.Code != DeliveryCodes.InvalidState)
            return false; // whole, or an IO error (locked, no access): never repaired
        return !(AtomicFile.Read(paths.StateFile(spec)).TryGetValue(out var file) && file.Exists && NewerVersion(file.Bytes));
    }

    /// <summary>The file is whole JSON naming a state version this app does not write (a newer Kodemancer's): not damage.</summary>
    private static bool NewerVersion(byte[] bytes)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("version", out var v) && v.TryGetInt32(out var version) && version != SpecState.CurrentVersion;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>One feature: set aside, rebuilt, or put back when Git holds nothing of it.</summary>
    private static Result<RebuiltFeature?, DeliveryError> RepairOne(GitRepository main, DeliveryPaths paths, string spec, DateTimeOffset now)
    {
        var file = paths.StateFile(spec);
        if (!IsDamaged(paths, spec) || !AtomicFile.Read(file).TryGetValue(out var snapshot) || !snapshot.Exists)
            return (RebuiltFeature?)null; // repaired or rewritten meanwhile
        var copy = file + ".damaged-" + now.UtcDateTime.ToString(Stamp, CultureInfo.InvariantCulture);
        while (File.Exists(copy))
            copy += "-1";
        var kept = AtomicFile.Write(copy, snapshot.Bytes, null);
        if (!kept.IsSuccess)
            return kept.Error;
        // The rebuilt state replaces the damaged file in one atomic write from the hash it was judged by: a kill at any point
        // leaves either the damaged file (repaired again on the next open) or the rebuilt one, never no file.
        var rebuilt = Rebuild(main, paths, spec, now, SalvagedBase(main, snapshot.Bytes), snapshot.Hash ?? AtomicFile.Hash(snapshot.Bytes));
        if (rebuilt is { IsSuccess: true, Value: not null })
        {
            System.Diagnostics.Trace.TraceInformation($"damaged state of {spec} copied to {copy} and rebuilt from Git");
            return rebuilt;
        }
        // Nothing in Git, or the rebuild stopped: the person's file was never touched, and this open's copy is not kept.
        File.Delete(copy);
        return rebuilt.IsSuccess ? new DeliveryError(RepairCodes.NothingInGit, $"`{spec}`: no integration branch and no plan commit on HEAD") : rebuilt.Error;
    }

    private static Result<RebuiltFeature?, DeliveryError> Rebuild(GitRepository main, DeliveryPaths paths, string spec, DateTimeOffset now, string? baseBranch,
        string replacing)
    {
        var refs = GitIntegrationRefs.List(main);
        if (!refs.TryGetValue(out var branches))
            return new DeliveryError(refs.Error.Code, refs.Error.Detail);
        if (branches.FirstOrDefault(b => b.SpecId == spec) is { } branch)
        {
            var one = Feature(main, paths, branch, now, baseBranch, replacing);
            return one.TryGetValue(out var feature) ? feature : one.Error;
        }
        var history = FromHistory(main, paths, spec, now, replacing);
        if (history.IsSuccess || history.Error.Code != RebuildCodes.PartlyIntegrated)
            return history;
        return Partly(main, paths, spec, now, baseBranch, replacing);
    }

    /// <summary>
    /// The checked-out branch holds the plan and some tasks' integration commits: the integration branch is made at HEAD
    /// (created from absent, never moved) and the feature is saved in progress, so the tasks not yet integrated run.
    /// </summary>
    private static Result<RebuiltFeature?, DeliveryError> Partly(GitRepository main, DeliveryPaths paths, string spec, DateTimeOffset now, string? baseBranch,
        string replacing)
    {
        if (!GitTreeReader.Head(main).TryGetValue(out var headSha) || !GitIntegrationRefs.FindReachable(main, headSha, $"plan({spec}): ").TryGetValue(out var plan) || plan is null)
            return (RebuiltFeature?)null;
        var localRef = "refs/heads/" + WorktreeLayout.IntegrationBranch(spec);
        var who = GitIdentity.Resolve(main).TryGetValue(out var id) ? id : GitIdentity.From(null, null);
        var created = GitRefs.AdvanceFromExpected(main, localRef, GitRefs.Absent, headSha, $"kodemancer: rebuild {spec} from HEAD", who);
        if (!created.IsSuccess)
            return new DeliveryError(created.Error.Code, created.Error.Detail);
        var loaded = SpecFolder.Load(paths, spec);
        if (!loaded.TryGetValue(out var folder))
            return loaded.Error;
        var saved = SaveState(main, paths, spec, folder, plan, headSha, localRef, delivered: false, now, baseBranch, replacing);
        return saved.TryGetValue(out var feature) ? feature : saved.Error;
    }

    /// <summary>
    /// The base branch the damaged bytes still name (<c>"base_branch": "…"</c>), when that branch exists and is a plain name;
    /// <see cref="SaveState"/> keeps it only when it still holds the approval point. Otherwise null and the hand-off says it
    /// does not know where to add the feature (never guessed from the checkout).
    /// </summary>
    private static string? SalvagedBase(GitRepository main, byte[] bytes)
    {
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        var match = BaseBranchField().Match(text);
        if (!match.Success)
            return null;
        var name = match.Groups["name"].Value;
        // Review: Kodemancer's own branches (a feature's integration or task branch) are never a base the work is handed to.
        if (name.StartsWith("kodemancer/", StringComparison.Ordinal) || name.Contains("..", StringComparison.Ordinal))
            return null;
        return GitRefs.Tip(main, "refs/heads/" + name) is { IsSuccess: true, Value: not null } ? name : null;
    }

    [GeneratedRegex("\"base_branch\"\\s*:\\s*\"(?<name>[A-Za-z0-9._/-]{1,200})\"", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex BaseBranchField();
}

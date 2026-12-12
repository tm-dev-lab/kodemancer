using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Presentation.Board;

/// <summary>Inputs that are not on disk: the spend cap is a run setting (<c>deliver --max-usd</c>), and the probe tells live run locks.</summary>
public sealed record SnapshotOptions
{
    public decimal? CapUsd { get; init; }

    /// <summary>
    /// M3-15: the project's limit per feature from Settings, read at every snapshot (it lives outside the repository, so no
    /// file change announces it; Settings reloads the feed after a save). The run uses the smaller of it and <see cref="CapUsd"/>.
    /// </summary>
    public Func<decimal?>? SettingsCapUsd { get; init; }

    public IProcessProbe Probe { get; init; } = new SystemProcessProbe();
}

/// <summary>
/// M3-04: reads a <see cref="ProjectSnapshot"/> through the Core and Hosting readers (<see cref="SpecFolder"/>,
/// <see cref="StateStore"/>, <see cref="PlannerStore"/>, <see cref="SpendLog"/>, <see cref="RunLock"/>, Git). A spec whose
/// files cannot be read becomes a <see cref="SpecProblem"/>; only a folder Git cannot open fails the whole read.
/// </summary>
public static class ProjectSnapshotReader
{
    private sealed record SpecRead(string SpecId, SpecFolder? Folder, SpecState? State, PlannerState? Planner, SpecHeader? Header);

    public static Result<ProjectSnapshot, PresentationError> Read(string repoRoot, SnapshotOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        ArgumentNullException.ThrowIfNull(options);
        var root = Path.GetFullPath(repoRoot);
        var opened = GitRepository.Open(root);
        if (!opened.TryGetValue(out var git))
            return new PresentationError(PresentationCodes.NotAGitRepository, opened.Error.ToString());
        using (git)
        {
            try
            {
                return Read(git, root, options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new PresentationError(DeliveryCodes.IoError, ex.Message);
            }
        }
    }

    private static ProjectSnapshot Read(GitRepository git, string root, SnapshotOptions options)
    {
        var head = GitBranches.HeadRef(git);
        var branch = head.IsSuccess && head.Value is { } r && r.StartsWith("refs/heads/", StringComparison.Ordinal) ? r["refs/heads/".Length..] : null;
        var name = new DirectoryInfo(root).Name;
        var paths = new DeliveryPaths(root);
        var settingsCap = options.SettingsCapUsd?.Invoke();
        var cap = new RunCap(Hosting.ProjectSettingsStore.Min(options.CapUsd, settingsCap),
            settingsCap is { } sc && (options.CapUsd is not { } lc || sc < lc));
        if (!Directory.Exists(paths.Root))
            return new ProjectSnapshot(name, branch, false, null, [], [], [], []);

        var problems = new List<SpecProblem>();
        // The locks are read before the states: a run writes its last state (a task waiting for you) and only then lets its lock
        // go, so a lock seen gone means the state read next is the run's last. Read the other way round, a state taken just
        // before that write met a lock already gone: a feature stopped with nothing waiting, offering Continue for one read.
        var ids = SpecIds(paths).ToList();
        var live = ids.Where(id => RunLock.IsLive(paths.LockFile(id), options.Probe)).ToHashSet(StringComparer.Ordinal);
        var specs = ids.Select(id => Load(paths, id, problems)).OfType<SpecRead>().ToList();
        var ideas = specs.Where(s => s.Header is { IsIdea: true }).Select(s => new IdeaItem(s.SpecId, s.Header!.Title, s.Header.Date)).ToList();
        // M3-24 (7): a parked feature holds no slot: it is drawn in its own section, never as the active lane.
        var actives = specs.Where(s => s.Folder is not null && s.State is { } st && ProjectGate.HoldsSlot(st))
            .Select(s => (Spec: s, Running: live.Contains(s.SpecId)))
            .OrderByDescending(a => a.Running).ThenBy(a => a.Spec.SpecId, StringComparer.Ordinal).ToList();
        LaneView? lane = null;
        if (actives.Count > 0)
        {
            var (spec, running) = actives[0];
            // M3-28: a live lock another process holds (the command line) is not a run the app hosts.
            lane = LaneProjection.Build(git, paths, spec.Folder!, spec.State!, running, cap) with
            {
                RunElsewhere = running && RunLock.HolderPid(paths.LockFile(spec.SpecId)) is { } pid && pid != options.Probe.CurrentPid,
            };
        }
        var persisted = QueueOrder.Load(paths);
        if (persisted.Problem is { } qp)
            problems.Add(new SpecProblem("", paths.QueueFile, qp.Code, qp.Detail));
        var queue = Queue(specs, actives.Count > 0 ? actives[0].Spec.SpecId : null, persisted.Order);
        return new ProjectSnapshot(name, branch, true, lane, queue, ideas, NeedsYou(git, paths, specs), problems)
        {
            Paused = ProjectPause.IsPaused(paths),
            Parked = Parked(git, paths, specs, cap),
            LastDelivered = LastDelivered(paths, specs), // M3-13
        };
    }

    /// <summary>M3-13: the completed feature whose hand-off (else final check, else approval) is the latest; null when none is completed.</summary>
    private static DeliveredFeature? LastDelivered(DeliveryPaths paths, IReadOnlyList<SpecRead> specs)
    {
        var last = specs.Where(s => s.Folder is not null && s.State is { Status: SpecStatus.Completed })
            .Select(s => (Spec: s, At: s.State!.Handoff?.At ?? s.State.Final?.At ?? s.State.Approval?.ApprovedAt))
            .OrderBy(x => x.At).ThenBy(x => x.Spec.SpecId, StringComparer.Ordinal).LastOrDefault();
        if (last.Spec is not { } spec)
            return null;
        var spend = SpendLog.Read(paths.SpendFile(spec.SpecId));
        return new DeliveredFeature(spec.SpecId, spec.Folder!.Spec.Title, spec.State!.Tasks.Count(t => t.Status == DeliveryTaskStatus.Done),
            spend.IsSuccess ? spend.Value.Spec.Usd : null, spec.State.Handoff, last.At) { BaseBranch = spec.State.BaseBranch };
    }

    /// <summary>M3-24 (7): the parked features, in spec order, each with its lane (a parked feature is never running).</summary>
    private static List<ParkedFeature> Parked(GitRepository git, DeliveryPaths paths, IReadOnlyList<SpecRead> specs, RunCap cap) =>
        specs.Where(s => s.Folder is not null && s.State is { } st && ProjectGate.IsParked(st))
            .Select(s =>
            {
                var state = s.State!;
                var task = state.Tasks.FirstOrDefault(t => t.TaskId == state.Parked!.TaskId);
                var wait = task is { Status: DeliveryTaskStatus.NeedsYou, NeedsYou: [.., var last] } ? last.Kind : (NeedsYouKind?)null;
                return new ParkedFeature(LaneProjection.Build(git, paths, s.Folder!, state, running: false, cap), state.Parked!, wait,
                    QueueOrder.Answered(paths, state, cap.Usd)); // review F-01: the queue's own rule, with the same run cap
            }).ToList();

    /// <summary>Spec folders and planner progress files with valid ids, in ordinal order.</summary>
    private static IEnumerable<string> SpecIds(DeliveryPaths paths)
    {
        var specsDir = Path.Combine(paths.Root, "specs");
        var folders = Directory.Exists(specsDir) ? Directory.EnumerateDirectories(specsDir).Select(Path.GetFileName) : [];
        var planners = Directory.Exists(paths.StateDir)
            ? Directory.EnumerateFiles(paths.StateDir, "*.planner.json").Select(f => Path.GetFileName(f)[..^".planner.json".Length])
            : [];
        return folders.Concat(planners).OfType<string>().Where(DeliveryIds.IsValid).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
    }

    /// <summary>One spec's files; a file locked or vanishing mid-read is that spec's problem, not the board's.</summary>
    private static SpecRead? Load(DeliveryPaths paths, string id, List<SpecProblem> problems)
    {
        try
        {
            return LoadFiles(paths, id, problems);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add(new SpecProblem(id, null, DeliveryCodes.IoError, ex.Message));
            return null;
        }
    }

    private static SpecRead? LoadFiles(DeliveryPaths paths, string id, List<SpecProblem> problems)
    {
        SpecHeader? header = null;
        SpecRead? Fail(string? file, DeliveryError e)
        {
            problems.Add(new SpecProblem(id, file, e.Code, e.Detail) { Title = header?.Title });
            return null;
        }

        SpecFolder? folder = null;
        var specFile = paths.SpecFile(id);
        if (File.Exists(specFile))
        {
            var parsed = SpecHeader.Parse(SharedRead.Text(specFile));
            if (!parsed.TryGetValue(out header))
                return Fail(specFile, parsed.Error);
            if (header.IsIdea)
                return new SpecRead(id, null, null, null, header);
            var loaded = SpecFolder.Load(paths, id);
            if (!loaded.TryGetValue(out folder))
                return Fail(specFile, loaded.Error);
        }
        var state = new StateStore(paths).Load(id);
        if (!state.IsSuccess)
            return Fail(paths.StateFile(id), state.Error);
        var planner = new PlannerStore(paths, id).Load();
        if (!planner.IsSuccess)
            return Fail(paths.PlannerFile(id), planner.Error);
        if (folder is null && planner.Value is null)
            return Fail(null, new DeliveryError(PresentationCodes.NoSpec, $"spec folder '{id}' has no spec.md and no planner progress"));
        return new SpecRead(id, folder, state.Value.State, planner.Value, header);
    }

    /// <summary>Every feature that is not the active one, not an idea and not completed, in the persisted queue order (M3-08), new ones by spec id.</summary>
    private static List<QueueItem> Queue(IReadOnlyList<SpecRead> specs, string? activeId, IReadOnlyList<string> persisted)
    {
        var items = new List<QueueItem>();
        var byId = specs.ToDictionary(s => s.SpecId, StringComparer.Ordinal);
        var order = QueueOrder.Reconcile(persisted, specs.Select(s => s.SpecId));
        foreach (var s in order.Select(id => byId[id]).Where(s => s.Header is not { IsIdea: true } && s.SpecId != activeId))
        {
            if (s.State?.Status == SpecStatus.Completed || s.Folder?.Spec.Status == SpecStatus.Completed
                || (s.Folder is not null && s.State is { } parked && ProjectGate.IsParked(parked))) // M3-24: drawn as stopped
                continue;
            var status = s.State is { } st && ProjectGate.IsActive(st) ? QueueStatus.Active
                : s.State?.Approval is not null ? QueueStatus.Approved
                // spec.md stays DRAFT through approval (its hash is approved), so the planner's phase tells planning from waiting.
                : s.Planner is { Phase: PlannerPhase.Planning or PlannerPhase.AwaitingAnswers } || s.Folder is null ? QueueStatus.Planning
                : QueueStatus.AwaitingApproval;
            var questions = s.Planner is { Phase: PlannerPhase.AwaitingAnswers } p ? p.Questions.Count : 0;
            items.Add(new QueueItem(items.Count + 1, s.SpecId, s.Folder?.Spec.Title ?? s.Planner!.Request, status, s.Folder?.Tasks.Tasks.Count ?? 0, questions));
        }
        return items;
    }

    /// <summary>
    /// NEEDS_YOU (but an old acceptance wait, M3-37) and BLOCKED tasks of every feature not completed, in spec then task order; then
    /// (M3-13 review round 2) the completed features held off their base branch.
    /// </summary>
    private static List<NeedsYouItem> NeedsYou(GitRepository git, DeliveryPaths paths, IReadOnlyList<SpecRead> specs)
    {
        var items = new List<NeedsYouItem>();
        foreach (var s in specs.Where(s => s.State is { Status: not SpecStatus.Completed }))
        {
            foreach (var t in s.State!.Tasks)
            {
                if (t.Status == DeliveryTaskStatus.NeedsYou && t.NeedsYou.Count > 0 && !LegacyWaits.IsOldAcceptance(t))
                    items.Add(new NeedsYouItem(s.SpecId, t.TaskId, t.NeedsYou[^1].Kind, JsonNamingPolicy.SnakeCaseLower.ConvertName(t.NeedsYou[^1].Kind.ToString()))
                    {
                        Facts = Facts(paths, s, t),
                    });
                else if (t.Status == DeliveryTaskStatus.Blocked)
                    items.Add(new NeedsYouItem(s.SpecId, t.TaskId, null, t.Block?.Code ?? nameof(DeliveryTaskStatus.Blocked).ToLowerInvariant())
                    {
                        Facts = Facts(paths, s, t),
                    });
            }
        }
        // M3-13 review round 2 (orchestrator, to confirm with the owner): held work never stalls silently. The queue goes on, and
        // the held feature is listed until its work is on the base branch (brought in by hand) or its branch is deleted.
        foreach (var s in specs.Where(s => s.Folder is not null && s.State is { Status: SpecStatus.Completed, Handoff: { IsHeld: true } }))
        {
            var state = s.State!;
            if (StillHeld(git, s.SpecId, state.BaseBranch))
                items.Add(new NeedsYouItem(s.SpecId, null, null, state.Handoff!.Code)
                {
                    Facts = new WaitFacts(s.Folder!.Spec.Title, state.Handoff.Detail, state.Handoff.At, null)
                    {
                        BaseBranch = state.BaseBranch,
                        Hold = Finish.HoldFacts.Of(state.Handoff.Code, state.Final, s.Folder.Spec.GlobalCriteria, state.Tasks.Count, state.Fixes.Count),
                    },
                });
        }
        // M3-39 (gap3/SameFile 7): a finished feature waiting for the person's answer about a file both changed, in every mode.
        foreach (var s in specs.Where(s => s.Folder is not null && s.State is { Status: SpecStatus.Completed, Handoff.IsSameFile: true, SameFile.Stage: SameFileStage.Asked }))
        {
            var state = s.State!;
            var q = state.SameFile!;
            items.Add(new NeedsYouItem(s.SpecId, null, null, state.Handoff!.Code)
            {
                Facts = new WaitFacts(s.Folder!.Spec.Title, state.Handoff.Detail, q.At, null)
                {
                    BaseBranch = state.BaseBranch,
                    SameFiles = q.Files.Select(f => f.Path).ToList(),
                    SameFileCanJoin = q.Files.All(f => f.CanJoin),
                    SameFileChecks = state.Final is not null,
                    Autonomous = AutonomyConsents.Covering(paths, s.SpecId) is not null,
                },
            });
        }
        // M3-38 (G1): a finished feature waiting for the person's name and email ("Your name and email · this computer").
        foreach (var s in specs.Where(s => s.Folder is not null && s.State is { Status: SpecStatus.Completed, Handoff: { IsWaitingForIdentity: true } }))
        {
            var state = s.State!;
            items.Add(new NeedsYouItem(s.SpecId, null, null, state.Handoff!.Code)
            {
                Facts = new WaitFacts(s.Folder!.Spec.Title, state.Handoff.Detail, state.Handoff.At, null) { BaseBranch = state.BaseBranch },
            });
        }
        return items;
    }

    /// <summary>The feature's branch still exists and its tip is not on the base branch (an unreadable base counts as held).</summary>
    private static bool StillHeld(GitRepository git, string specId, string? baseBranch)
    {
        if (!GitRefs.Tip(git, "refs/heads/" + WorktreeLayout.IntegrationBranch(specId)).TryGetValue(out var tip) || tip is null)
            return false;
        if (baseBranch is null || !GitRefs.Tip(git, "refs/heads/" + baseBranch).TryGetValue(out var on) || on is null)
            return true;
        return !(GitBranches.IsAncestor(git, tip, on).TryGetValue(out var contained) && contained);
    }

    /// <summary>
    /// M3-11: the output of a failed <c>setup-done</c> check, from its record's detail (<c>host_setup_verify_failed: …</c>, as
    /// <see cref="HostSetupResume"/> writes it); null for the request's own record.
    /// </summary>
    internal static string? FailedCheck(string? detail)
    {
        const string prefix = RunnerCodes.HostSetupVerifyFailed + ": ";
        return detail is not null && detail.StartsWith(prefix, StringComparison.Ordinal) ? detail[prefix.Length..] : null;
    }

    /// <summary>
    /// M3-22l: the runner stores a wait as "&lt;code&gt;: &lt;detail&gt;" (<c>TaskRun.Park</c>); a question's and a scope request's code is their
    /// kind's, so the panels get the agent's own words ("question: Task T04 needs …" showed the code). Other kinds keep the stored
    /// text: their code adds meaning (a budget's binding cap) or is read from it (<see cref="FailedCheck"/>).
    /// </summary>
    public static string? WaitDetail(NeedsYouRecord? record)
    {
        if (record is not { Kind: NeedsYouKind.Question or NeedsYouKind.NeedsScope })
            return record?.Detail;
        var prefix = JsonNamingPolicy.SnakeCaseLower.ConvertName(record.Kind.ToString()) + ": ";
        return record.Detail.StartsWith(prefix, StringComparison.Ordinal) ? record.Detail[prefix.Length..] : record.Detail;
    }

    /// <summary>The index of the first record of the trailing run of host-setup records (the current wait).</summary>
    private static int SetupStart(IReadOnlyList<NeedsYouRecord> records)
    {
        var start = records.Count - 1;
        while (start > 0 && records[start - 1].Kind == NeedsYouKind.HostSetup)
            start--;
        return start;
    }

    /// <summary>M3-10: what the panels show about a waiting task; the options are the runner's own (Q12), from the planned tier.</summary>
    private static WaitFacts Facts(DeliveryPaths paths, SpecRead spec, TaskState task)
    {
        var doc = spec.Folder?.Tasks.Tasks.FirstOrDefault(d => d.Id == task.TaskId);
        var last = task.Status == DeliveryTaskStatus.NeedsYou && task.NeedsYou.Count > 0 ? task.NeedsYou[^1] : null;
        var setup = last is { Kind: NeedsYouKind.HostSetup } ? task.HostSetup : null;
        var failed = setup is null ? null : FailedCheck(last!.Detail);
        // M3-11: a failed check adds a record; the wait began with the first record of this host-setup wait, not the last.
        var since = setup is null ? last?.At : task.NeedsYou.Skip(SetupStart(task.NeedsYou)).First().At;
        return new WaitFacts(doc?.Title ?? task.TaskId, WaitDetail(last) ?? task.Block?.Detail, since, doc?.Tier)
        {
            HostSetup = setup,
            CheckFailedAt = failed is null ? null : last!.At,
            CheckOutput = failed,
            Attempt = task.AttemptLog.Count,
            OpenFindings = task.Findings.Where(f => f.Status == FindingStatus.Open).ToList(),
            Tries = task.AttemptLog,
            Options = doc is null ? [] : Unblock.OptionsFor(task, doc.Tier),
            Rejections = task.Attempts,
            BlockCode = task.Status == DeliveryTaskStatus.Blocked ? task.Block?.Code : null,
            TaskFile = doc is null ? null : paths.TaskFile(spec.SpecId, task.TaskId),
            ScopeAsked = ScopeGrants.Requested(task),
            ScopeOffer = ScopeGrants.Requested(task).Count > 0 ? ScopeGrants.Offer(task) : null,
            LastSummary = task.LastResult?.Summary is { Length: > 0 } said ? said.Trim() : null,
            Decisions = task.DecidedAlone,
            FailureTail = task.LastFailureTail,
            LastSetup = task.LastSetup,
            LogFolder = Path.Combine(paths.Root, "logs", spec.SpecId, task.TaskId),
        };
    }
}

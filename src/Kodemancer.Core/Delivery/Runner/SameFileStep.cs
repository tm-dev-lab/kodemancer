using Kodemancer.Core.Models;
using System.Text;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// M3-39: applies the person's answer to "you and the AI changed the same file", in the run that follows it, before the final
/// check. In order, each step durable before the next, so a kill anywhere resumes: (1) the answer still fits (the same tips, and
/// for working files the same bytes; else it is dropped and asked again); (2) every version is backed up and read back; (3) each
/// Join both is made (a plain 3-way merge first; the model only where that conflicts, within the feature's spending limit) and
/// stored; (4) the commit on the feature's branch (Keep mine / Join both; for the person's commits, a merge commit with their
/// branch) is named in the state with the final check re-armed, then the branch moves by compare-and-swap. The person's branch and
/// working folder are never written here: the hand-off does that once the check passes. Nothing is pushed, rewritten or forced.
/// Any refusal changes nothing of the person's, drops the answer with a coded warning, and the hand-off asks again.
/// </summary>
internal sealed class SameFileStep(RunnerParts parts, RunState state, CancellationToken ct)
{
    private readonly List<DeliveryWarning> _warnings = [];

    private FileBackups Backups => new(parts.Paths, state.SpecId);

    private string Root => parts.Main.WorkingDirectory!;

    /// <summary>Where the person's working files are (the folder their branch is checked out in, a linked worktree too: review F-04).</summary>
    private string Folder(SameFileState q) => q.RunIn ?? Root;

    private string IntegrationRef => "refs/heads/" + WorktreeLayout.IntegrationBranch(state.SpecId);

    /// <summary>The run's Completed report, with this step's warnings; or the spending-limit wait (the answer kept for the next run).</summary>
    public async Task<RunReport> RunAsync(RunReport completed)
    {
        var report = await ApplyAsync().ConfigureAwait(false);
        return (report ?? completed) with { Warnings = [.. completed.Warnings, .. _warnings] };
    }

    private async Task<RunReport?> ApplyAsync()
    {
        if (state.State.SameFile is not { } q)
            return null;
        var tip = GitRefs.Tip(parts.Main, IntegrationRef).TryGetValue(out var t) ? t : null;
        if (q.Stage == SameFileStage.Committing)
            return Resume(q, tip);
        if (q.Stage != SameFileStage.Answered)
            return null;
        var current = state.State.BaseBranch is { } b && GitRefs.Tip(parts.Main, "refs/heads/" + b).TryGetValue(out var c) ? c : null;
        if (tip != q.Tip || current != q.BaseTip)
            return Again(q, SameFileCodes.Changed, "the project or the feature moved since you answered");
        if (Drifted(q) is { } drifted)
            return Again(q, SameFileCodes.Changed, $"{drifted} changed since you answered");
        var versions = new Dictionary<string, (byte[]? Mine, byte[]? Ai, byte[]? Base)>(StringComparer.Ordinal);
        foreach (var f in q.Files)
        {
            var read = Versions(q, f);
            if (!read.TryGetValue(out var v))
                return Again(q, read.Error.Code, read.Error.Detail);
            versions[f.Path] = v;
            // The version not kept is the one Restore offers (saved again after an answer changed: it follows this one, F-03).
            if (v.Mine is not null && Backups.Save(f.Path, BackupKind.Yours, v.Mine, q.Id, f.Choice != SameFileChoice.KeepMine, parts.Options.Clock(), q.RunIn) is { IsSuccess: false } mineNotSaved)
                return Again(q, mineNotSaved.Error.Code, mineNotSaved.Error.Detail);
            if (v.Ai is not null && Backups.Save(f.Path, BackupKind.Ai, v.Ai, q.Id, f.Choice == SameFileChoice.KeepMine, parts.Options.Clock(), q.RunIn) is { IsSuccess: false } aiNotSaved)
                return Again(q, aiNotSaved.Error.Code, aiNotSaved.Error.Detail);
        }
        parts.Options.CrashPoint?.Invoke(RunnerCrashPoints.AfterSameFileBackedUp);
        foreach (var f in q.Files.Where(f => f.Choice == SameFileChoice.Join && f.Joined is null).ToList())
        {
            var joined = await JoinAsync(q, f, versions[f.Path]).ConfigureAwait(false);
            if (joined.Wait is { } wait)
                return wait;
            if (joined.Error is { } error)
            {
                if (error.Code is SameFileCodes.JoinWithheld or SameFileCodes.JoinTooLarge or SameFileCodes.JoinNotText) // never offered again for it
                    q = q with { Files = q.Files.Select(e => e.Path == f.Path ? e with { JoinRefused = error.Code } : e).ToList() };
                return Again(q, error.Code, error.Detail);
            }
            q = q with { Files = q.Files.Select(e => e.Path == f.Path ? e with { Joined = joined.Sha, JoinedByModel = joined.ByModel } : e).ToList() };
            if (state.Replace(state.State with { SameFile = q }) is { } notSaved)
                return Stopped(notSaved);
            parts.Options.CrashPoint?.Invoke(RunnerCrashPoints.AfterSameFileJoined);
        }
        return Commit(q, versions);
    }

    /// <summary>The first working file whose bytes are no longer those the answer was given for (only for uncommitted changes).</summary>
    private string? Drifted(SameFileState q)
    {
        if (q.Source != SameFileSource.Uncommitted)
            return null;
        foreach (var f in q.Files)
        {
            var read = AtomicFile.Read(Path.Combine(Folder(q), f.Path));
            if (!read.TryGetValue(out var snap) || (snap.Exists ? snap.Hash : null) != f.Mine?.Sha256)
                return f.Path;
        }
        return null;
    }

    private Result<(byte[]? Mine, byte[]? Ai, byte[]? Base), DeliveryError> Versions(SameFileState q, SameFileEntry f)
    {
        byte[]? mine;
        if (q.Source == SameFileSource.Uncommitted)
        {
            var read = AtomicFile.Read(Path.Combine(Folder(q), f.Path));
            if (!read.TryGetValue(out var snap))
                return read.Error;
            mine = snap.Exists ? snap.Bytes : null;
        }
        else if (Blob(f.Mine) is { } m)
            mine = m;
        else if (f.Mine is null)
            mine = null;
        else
            return new DeliveryError(SameFileCodes.Changed, $"your version of {f.Path} cannot be read");
        var ai = f.Ai is null ? null : Blob(f.Ai);
        var origin = f.Base is null ? null : Blob(f.Base);
        if ((f.Ai is not null && ai is null) || (f.Base is not null && origin is null))
            return new DeliveryError(SameFileCodes.Changed, $"a version of {f.Path} cannot be read");
        if ((mine is null ? null : AtomicFile.Hash(mine)) != f.Mine?.Sha256 || (ai is null ? null : AtomicFile.Hash(ai)) != f.Ai?.Sha256)
            return new DeliveryError(SameFileCodes.Changed, $"{f.Path} is not as it was when you answered");
        return (mine, ai, origin);
    }

    private byte[]? Blob(FileVersion? v) => v?.Blob is { } blob && GitSameFile.Bytes(parts.Main, blob).TryGetValue(out var bytes) ? bytes : null;

    private sealed record Joined(string? Sha, bool ByModel, DeliveryError? Error, RunReport? Wait);

    /// <summary>
    /// One Join both. The versions as Git would store them (the person's working file through the repository's clean filters), then
    /// Git's own 3-way merge; only a conflict goes to the model, after the feature's limit is checked, and its text is refused
    /// unless it is whole (no conflict marker left, not empty). Stored with the backups before anything else uses it. A kill
    /// between the model's answer and the store pays for that join again on the next run (the answer is not saved half-way).
    /// </summary>
    private async Task<Joined> JoinAsync(SameFileState q, SameFileEntry f, (byte[]? Mine, byte[]? Ai, byte[]? Base) v)
    {
        if (!f.CanJoin || v.Mine is null || v.Ai is null)
            return new(null, false, new DeliveryError(SameFileCodes.InvalidAnswer, $"{f.Path} cannot be joined"), null);
        Result<string, GitError> mineBlob = q.Source == SameFileSource.Uncommitted ? GitSameFile.Store(parts.Main, f.Path, v.Mine) : f.Mine!.Blob!;
        if (!mineBlob.TryGetValue(out var mineId))
            return new(null, false, new DeliveryError(mineBlob.Error.Code, mineBlob.Error.Detail), null);
        var merged = GitSameFile.MergeFile(parts.Main, f.Path, f.Base?.Blob, mineId, f.Ai!.Blob!);
        if (!merged.TryGetValue(out var mergedId))
            return new(null, false, new DeliveryError(merged.Error.Code, merged.Error.Detail), null);
        byte[] bytes;
        var byModel = false;
        if (mergedId is not null && GitSameFile.Bytes(parts.Main, mergedId).TryGetValue(out var clean))
            bytes = clean;
        else
        {
            if (parts.Options.Joiner is not { } joiner)
                return new(null, false, new DeliveryError(SameFileCodes.JoinUnavailable, $"{f.Path}: both changes touch the same lines and no AI service can join them in this run"), null);
            var mineBytes = GitSameFile.Bytes(parts.Main, mineId).TryGetValue(out var mineClean) ? mineClean : v.Mine;
            // Review F-06: a model gets bounded text only; anything else is never sent, nor re-encoded on the way back.
            byte[][] sides = [mineBytes, v.Ai, v.Base ?? []];
            if (sides.Any(x => x.Length > SameFileLimits.JoinBytes))
                return new(null, false, new DeliveryError(SameFileCodes.JoinTooLarge, $"{f.Path} is larger than {SameFileLimits.JoinBytes / 1024} KB, too large to join"), null);
            if (sides.Any(x => Strict(x) is null))
                return new(null, false, new DeliveryError(SameFileCodes.JoinNotText, $"{f.Path} is not UTF-8 text, so it is not sent to an AI service"), null);
            var (mineText, aiText, baseText) = (Strict(mineBytes)!, Strict(v.Ai)!, Strict(v.Base ?? [])!);
            if (new[] { baseText, mineText, aiText }.Any(Permissions.SecretRedactor.ContainsSecret))
                return new(null, false, new DeliveryError(SameFileCodes.JoinWithheld, $"{f.Path} holds what looks like a secret, so it is not sent to an AI service"), null);
            var spend = SpendLog.Read(parts.Paths.SpendFile(state.SpecId));
            if (!spend.TryGetValue(out var spent))
                return new(null, false, spend.Error, null);
            if (SpendCaps.Reached(parts.Options.SpecBudget, spent.Spec))
                return new(null, false, null, new RunReport(RunEnd.NeedsYou, RunnerCodes.SpecBudget, null,
                    $"spent {spent.Spec.Usd} USD on the spec; joining {f.Path} waits") { Wait = NeedsYouKind.Budget });
            var outcome = await joiner.JoinAsync(new JoinRequest(Root, state.SpecId, f.Path, baseText, mineText, aiText), ct).ConfigureAwait(false);
            if (outcome.Text is not { } text)
                return new(null, false, new DeliveryError(outcome.Code ?? SameFileCodes.JoinFailed, outcome.Detail), null);
            if (Refused(text, mineText, aiText) is { } why)
                return new(null, false, new DeliveryError(SameFileCodes.JoinFailed, why), null);
            bytes = Encoding.UTF8.GetBytes(text);
            byModel = true;
        }
        var saved = Backups.Save(f.Path, BackupKind.Joined, bytes, q.Id, shown: false, parts.Options.Clock());
        return saved.TryGetValue(out var backup) ? new(backup.Sha256, byModel, null, null) : new(null, false, saved.Error, null);
    }

    /// <summary>The bytes as UTF-8 text (a byte order mark kept as it is), or null when they are not valid UTF-8.</summary>
    private static string? Strict(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Why the model's joined text is refused, or null: empty while a side had text, or a conflict marker left in it.</summary>
    internal static string? Refused(string text, string mine, string ai)
    {
        if (text.Trim().Length == 0 && (mine.Trim().Length > 0 || ai.Trim().Length > 0))
            return "the joined version came back empty";
        var lines = text.Split('\n');
        if (lines.Any(l => l.StartsWith("<<<<<<<", StringComparison.Ordinal) || l.StartsWith(">>>>>>>", StringComparison.Ordinal))
            && !mine.Contains("<<<<<<<", StringComparison.Ordinal) && !ai.Contains("<<<<<<<", StringComparison.Ordinal))
            return "the joined version still has conflict markers";
        return null;
    }

    /// <summary>Names the commit and re-arms the check in one write, then moves the feature's branch; a kill on either side resumes.</summary>
    private RunReport? Commit(SameFileState q, Dictionary<string, (byte[]? Mine, byte[]? Ai, byte[]? Base)> versions)
    {
        var files = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var f in q.Files)
        {
            string? blob;
            switch (f.Choice)
            {
                case SameFileChoice.KeepAi when q.Source == SameFileSource.Uncommitted:
                    continue; // the feature already holds it, as proven
                case SameFileChoice.KeepAi:
                    blob = f.Ai?.Blob;
                    break;
                case SameFileChoice.KeepMine when q.Source == SameFileSource.Committed:
                    blob = f.Mine?.Blob;
                    break;
                default:
                    var bytes = f.Choice == SameFileChoice.KeepMine ? versions[f.Path].Mine : Backups.Read(f.Joined ?? "").TryGetValue(out var j) ? j : null;
                    if (f.Choice == SameFileChoice.Join && bytes is null)
                        return Again(q, BackupCodes.NotFound, $"the joined version of {f.Path} is missing");
                    if (bytes is null)
                    {
                        blob = null;
                        break;
                    }
                    var stored = GitSameFile.Store(parts.Main, f.Path, bytes);
                    if (!stored.TryGetValue(out var id))
                        return Again(q, stored.Error.Code, stored.Error.Detail);
                    blob = id;
                    break;
            }
            files[f.Path] = blob;
        }
        if (files.Count == 0 && q.Source == SameFileSource.Uncommitted)
            return Applied(q with { Stage = SameFileStage.Applied, Commit = null });
        var made = GitSameFile.Commit(parts.Main, q.Tip, q.Source == SameFileSource.Committed ? q.BaseTip : null, files, Message(q), parts.Identity, parts.Options.Clock());
        if (!made.TryGetValue(out var commit))
            return Again(q, made.Error.Code, made.Error.Detail);
        var committing = q with { Stage = SameFileStage.Committing, Commit = commit };
        // Re-armed with the commit named, in one write: a kill before the move checks again; nothing is handed off unchecked.
        var final = state.State.Final is { } f0 ? f0 with { Status = FinalVerificationStatus.Unavailable, Detail = "your answer about the same file changed the work; checking again" } : null;
        if (state.Replace(state.State with { SameFile = committing, Final = final }) is { } notSaved)
            return Stopped(notSaved);
        parts.Options.CrashPoint?.Invoke(RunnerCrashPoints.BeforeSameFileCommitted);
        return Resume(committing, q.Tip);
    }

    /// <summary>Committing: the branch is moved from the asked tip onto the named commit, or found there already.</summary>
    private RunReport? Resume(SameFileState q, string? tip)
    {
        if (tip == q.Tip && q.Commit is { } commit)
        {
            var moved = GitRefs.AdvanceFromExpected(parts.Main, IntegrationRef, q.Tip, commit, $"kodemancer: your answer about the same file in {state.SpecId}", parts.Identity);
            if (!moved.IsSuccess)
                return Stopped(new DeliveryError(moved.Error.Code, moved.Error.Detail));
            parts.Options.CrashPoint?.Invoke(RunnerCrashPoints.AfterSameFileCommitted);
            tip = commit;
        }
        if (tip != q.Commit)
            return Again(q, SameFileCodes.Changed, "the feature moved since you answered");
        return Applied(q with { Stage = SameFileStage.Applied });
    }

    private RunReport? Applied(SameFileState q)
    {
        if (state.Replace(state.State with { SameFile = q }) is { } notSaved)
            return Stopped(notSaved);
        _warnings.Add(new DeliveryWarning(SameFileCodes.Applied, q.ChecksAgain && state.State.Final is not null
            ? $"your answer about {Names(q)} is on the feature; every goal is checked again"
            : q.ChecksAgain ? $"your answer about {Names(q)} is on the feature (this feature has no final check)"
            : $"your answer about {Names(q)} needs no change to the feature; it goes in as proven"));
        return null;
    }

    /// <summary>Drops the answer (back to the question, its files as asked) with a coded warning; nothing of the person's changed.</summary>
    private RunReport? Again(SameFileState q, string code, string detail)
    {
        var asked = q with { Stage = SameFileStage.Asked, AnsweredAt = null, Commit = null, AskedAgain = code, Files = q.Files.Select(f => f with { Choice = null, Joined = null, JoinedByModel = false }).ToList() };
        _warnings.Add(new DeliveryWarning(code, detail + "; nothing was changed, and you are asked again"));
        return state.Replace(state.State with { SameFile = asked }) is { } notSaved ? Stopped(notSaved) : null;
    }

    private static RunReport Stopped(DeliveryError error) => new(RunEnd.Stopped, error.Code, null, error.Detail);

    private static string Names(SameFileState q) => string.Join(", ", q.Files.Take(3).Select(f => f.Path)) + (q.Files.Count > 3 ? ", ..." : "");

    private static string Message(SameFileState q)
    {
        var sb = new StringBuilder("kodemancer: your answer about the same file\n\n");
        foreach (var f in q.Files)
            sb.Append(f.Choice switch
            {
                SameFileChoice.Join => "joined both changes in ",
                SameFileChoice.KeepMine => "kept your version of ",
                _ => "kept the AI's version of ",
            }).Append(f.Path).Append('\n');
        return sb.ToString();
    }
}

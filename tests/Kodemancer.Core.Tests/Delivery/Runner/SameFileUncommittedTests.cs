using Kodemancer.Core.Delivery.Plan;
using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-39 (a): the person changed, without committing, a file the feature changes too, in the project folder where their branch is
/// checked out. Asked in every mode, never resolved alone; each answer delivers exactly what was chosen, backs up what is not kept
/// (verified before any working file changes), checks every goal again where the answer changed the work, and resumes after a kill.
/// </summary>
public sealed class SameFileUncommittedTests : IDisposable
{
    private const string Mine = "# invoicer\n\nCreate and send invoices\nTrack who has paid\nThe end\nSend a reminder when an invoice is late\n";
    private readonly SameFileWorld _w = new();

    public void Dispose() => _w.Dispose();

    private string AiReadme => _w.AiWrites[SameFileWorld.Readme];

    private async Task<RunReport> Asked(string mine = Mine)
    {
        _w.PersonWrites(SameFileWorld.Readme, mine);
        var report = await _w.Run();
        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        return report;
    }

    [Fact]
    public async Task Run_OnlyThePersonChangedAFile_LeftAlone_StagedToo_Delivered()
    {
        _w.PersonWrites("notes.txt", "my notes\n");
        _w.PersonWrites("draft.txt", "untracked draft\n");
        using (var repo = new Repository(_w.Fx.RepoPath))
            Commands.Stage(repo, "draft.txt");

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal(_w.FeatureTip, _w.MainTip);
        Assert.Equal("my notes\n", _w.Text("notes.txt"));
        Assert.Equal(AiReadme, _w.Text(SameFileWorld.Readme));
        using var after = new Repository(_w.Fx.RepoPath);
        Assert.Equal(FileStatus.NewInIndex, after.RetrieveStatus("draft.txt")); // still staged, untouched
        Assert.Equal(FileStatus.ModifiedInWorkdir, after.RetrieveStatus("notes.txt"));
        Assert.Null(_w.Fx.State().SameFile);
    }

    [Fact]
    public async Task Run_IgnoredFileWhereTheFeatureWrites_NeverCounts_BackedUpThenReplaced()
    {
        _w.AiWrites["build.log"] = "the AI's log\n";
        _w.Fx.Reviewer.Default = r =>
        {
            // Ignored only once the feature committed it (the rule reaches the task worktrees too).
            if (r.Task.Id == FinalVerification.ScratchId && !File.Exists(_w.Path("build.log")))
            {
                File.AppendAllText(Path.Combine(_w.Fx.RepoPath, ".git", "info", "exclude"), "build.log\nout/\n");
                _w.PersonWrites("build.log", "my local log\n");
                _w.PersonWrites("out/cache.bin", "cache\n");
            }
            return FakeReviewer.Approve(r);
        };

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal("the AI's log\n", _w.Text("build.log"));
        Assert.Equal("cache\n", _w.Text("out/cache.bin"));
        var kept = Assert.Single(_w.Backups.List().Value, b => b.Path == "build.log");
        Assert.Equal(BackupKind.Replaced, kept.Kind);
        Assert.True(kept.Shown); // review F-02: offered with Restore
        Assert.Equal("my local log\n", Encoding.UTF8.GetString(_w.Backups.Read(kept.Sha256).Value));
    }

    [Fact]
    public async Task Run_PersonChangedTheSameFile_Asked_NothingMovedOrTouched_NoBackupYet()
    {
        var report = await Asked();

        Assert.Equal(_w.Start, _w.MainTip);
        Assert.Equal(Mine, _w.Text(SameFileWorld.Readme));
        var q = _w.Question;
        Assert.Equal((SameFileStage.Asked, SameFileSource.Uncommitted), (q.Stage, q.Source));
        var f = Assert.Single(q.Files);
        Assert.Equal(SameFileWorld.Readme, f.Path);
        Assert.Equal(AtomicFile.Hash(Encoding.UTF8.GetBytes(Mine)), f.Mine!.Sha256);
        Assert.True(f.CanJoin);
        Assert.Empty(_w.Backups.List().Value);
        Assert.Equal(1, _w.FinalCalls);
        Assert.Null(report.Handoff!.Command);
    }

    [Fact]
    public async Task Run_SameChangeOnBothSides_NotAsked_Delivered()
    {
        _w.PersonWrites(SameFileWorld.Readme, AiReadme);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal(_w.FeatureTip, _w.MainTip);
        Assert.Null(_w.Fx.State().SameFile);
    }

    [Fact]
    public async Task Run_Autonomous_AskedToo_NeverResolvedAlone()
    {
        _w.PersonWrites(SameFileWorld.Readme, Mine);

        var report = await _w.Run(_w.Options(AutonomyMode.Autonomous));
        var again = await _w.Run(_w.Options(AutonomyMode.Autonomous));

        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        Assert.Equal(HandoffCodes.SameFile, again.Handoff?.Code);
        Assert.Equal(SameFileStage.Asked, _w.Question.Stage);
        Assert.Equal(Mine, _w.Text(SameFileWorld.Readme));
        Assert.Equal(_w.Start, _w.MainTip);
        Assert.Empty(_w.Joiner.Calls);
    }

    [Fact]
    public async Task KeepTheAis_BacksUpYoursFirst_DeliversAsProven_NoCheckAgain_RestorePutsExactBytesBack()
    {
        byte[] mine = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("line one\r\nno newline at the end")]; // BOM, CRLF, no final newline
        _w.PersonWrites(SameFileWorld.Readme, mine);
        Assert.Equal(HandoffCodes.SameFile, (await _w.Run()).Handoff?.Code);
        Assert.Equal(AtomicFile.Hash(mine), _w.Question.Files[0].Mine!.Sha256);
        Assert.True(_w.Answer(SameFileChoice.KeepAi).IsSuccess);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal(AiReadme, _w.Text(SameFileWorld.Readme));
        Assert.Equal(1, _w.FinalCalls); // the AI's version is what was proven
        Assert.Equal(SameFileStage.Delivered, _w.Question.Stage);
        var yours = Assert.Single(_w.Backups.List().Value, b => b.Kind == BackupKind.Yours);
        Assert.True(yours.Shown);
        var restored = _w.Fx.Runner(_w.Options()).RestoreBackup(RunnerFixture.Spec, yours.Id);
        Assert.True(restored.IsSuccess, restored.ToString());
        Assert.Equal(mine, _w.Bytes(SameFileWorld.Readme));
        Assert.NotNull(restored.Value.RestoredAt);
        Assert.Equal(_w.FeatureTip, _w.MainTip); // Restore never commits nor moves a branch
        Assert.Contains(_w.Backups.List().Value, b => b.Kind == BackupKind.BeforeRestore && b.Sha256 == AtomicFile.Hash(Encoding.UTF8.GetBytes(AiReadme)));
    }

    [Fact]
    public async Task KeepMine_CommittedOnTheFeature_CheckedAgain_Delivered_AisVersionBackedUp()
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.KeepMine).IsSuccess);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal(2, _w.FinalCalls);
        Assert.Equal(Mine, _w.Text(SameFileWorld.Readme));
        Assert.Equal(Mine, _w.Committed(_w.MainTip!, SameFileWorld.Readme));
        var ai = Assert.Single(_w.Backups.List().Value, b => b.Kind == BackupKind.Ai);
        Assert.True(ai.Shown);
        Assert.Contains(report.Warnings, w => w.Code == SameFileCodes.Applied);
    }

    [Fact]
    public async Task JoinBoth_PlainMergeFits_NoModel_CheckedAgain_Delivered()
    {
        const string mine = "# invoicer (mine)\n\nCreate and send invoices\nTrack who has paid\nThe end\n";
        await Asked(mine);
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Empty(_w.Joiner.Calls);
        Assert.Equal("# invoicer (mine)\n\nCreate and send invoices\nTrack who has paid\nThe end\nDownload all invoices as a CSV file\n", _w.Text(SameFileWorld.Readme));
        Assert.Equal(2, _w.FinalCalls);
        var yours = Assert.Single(_w.Backups.List().Value, b => b.Kind == BackupKind.Yours);
        Assert.True(yours.Shown);
        Assert.False(_w.Question.Files[0].JoinedByModel);
    }

    [Fact]
    public async Task JoinBoth_Conflict_TheModelJoins_CheckedAgain_Delivered()
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);

        var report = await _w.Run();

        var call = Assert.Single(_w.Joiner.Calls);
        Assert.Equal((Mine, AiReadme, SameFileWorld.Original), (call.Mine, call.Ai, call.Base));
        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal(Mine + "Download all invoices as a CSV file\n", _w.Text(SameFileWorld.Readme));
        Assert.True(_w.Question.Files[0].JoinedByModel);
    }

    [Fact]
    public async Task JoinBoth_SpendingLimitReached_NoModelCall_WaitsOnTheLimit_AnswerKept()
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);
        Assert.True(SpendLog.Append(_w.Fx.SpendFile, new SpendEntry(DateTimeOffset.UnixEpoch, RunnerFixture.Spec, "T1", "executor", "c", "m", 1, 1, 5m)).IsSuccess);

        var report = await _w.Run(_w.Options() with { SpecBudget = new Core.Agents.RunBudget(MaxUsd: 5m) });

        Assert.Equal((RunEnd.NeedsYou, NeedsYouKind.Budget), (report.End, report.Wait));
        Assert.Empty(_w.Joiner.Calls);
        Assert.Equal(SameFileStage.Answered, _w.Question.Stage);
        Assert.Equal(Mine, _w.Text(SameFileWorld.Readme));
        Assert.Equal(_w.Start, _w.MainTip);
    }

    [Theory]
    [InlineData("<<<<<<< mine\nboth\n=======\nlines\n>>>>>>> ai\n")]
    [InlineData("")]
    public async Task JoinBoth_ModelTextRefused_NothingChanged_AskedAgain(string text)
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);
        _w.Joiner.Answer = _ => new JoinOutcome(text, null, "joined");

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        Assert.Contains(report.Warnings, w => w.Code == SameFileCodes.JoinFailed);
        Assert.Equal(SameFileStage.Asked, _w.Question.Stage);
        Assert.Equal(Mine, _w.Text(SameFileWorld.Readme));
        Assert.Equal(1, _w.FinalCalls);
    }

    [Fact]
    public async Task Answer_ThenThePersonEditsAgain_NothingApplied_AskedAboutTheNewVersion()
    {
        await Asked();
        var first = _w.Question.Fingerprint;
        Assert.True(_w.Answer(SameFileChoice.KeepAi).IsSuccess);
        _w.PersonWrites(SameFileWorld.Readme, Mine + "one more line\n");

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        Assert.Contains(report.Warnings, w => w.Code == SameFileCodes.Changed);
        Assert.NotEqual(first, _w.Question.Fingerprint);
        Assert.Equal(Mine + "one more line\n", _w.Text(SameFileWorld.Readme));
        Assert.Equal(_w.Start, _w.MainTip);
    }

    [Fact]
    public async Task Answer_StaleOrIncomplete_Refused_NothingRecorded()
    {
        await Asked();
        var runner = _w.Fx.Runner(_w.Options());

        Assert.Equal(SameFileCodes.Changed, _w.Answer(SameFileChoice.KeepAi, shown: "0000").Error.Code);
        Assert.Equal(SameFileCodes.InvalidAnswer, runner.AnswerSameFile(RunnerFixture.Spec, new Dictionary<string, SameFileChoice>(), null).Error.Code);
        Assert.Equal(SameFileStage.Asked, _w.Question.Stage);
    }

    [Fact]
    public async Task KeepMine_GoalNoLongerMet_HeldForPlanTheFix_NoFixTaskMadeAlone()
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.KeepMine).IsSuccess);
        _w.FailNextFinalProof();

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.HeldNotProven, report.Handoff?.Code);
        Assert.Equal(FinalVerificationStatus.Failed, _w.Fx.State().Final!.Status);
        Assert.Null(_w.Fx.State().Final!.Fix);
        Assert.Equal(Mine, _w.Text(SameFileWorld.Readme));
        Assert.Equal(_w.Start, _w.MainTip);
    }

    [Theory]
    [InlineData(RunnerCrashPoints.AfterSameFileBackedUp)]
    [InlineData(RunnerCrashPoints.AfterSameFileJoined)]
    [InlineData(RunnerCrashPoints.BeforeSameFileCommitted)]
    [InlineData(RunnerCrashPoints.AfterSameFileCommitted)]
    [InlineData(RunnerCrashPoints.BeforeSameFileWritten)]
    public async Task JoinBoth_KilledAtEachStep_Resumes_OneCommit_OneModelCall_Delivered(string point)
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _w.Run(_w.KilledAt(point)));
        Assert.Equal(_w.Start, _w.MainTip);
        Assert.Equal(Mine, _w.Text(SameFileWorld.Readme));
        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal(Mine + "Download all invoices as a CSV file\n", _w.Text(SameFileWorld.Readme));
        Assert.Single(_w.Joiner.Calls);
        using var repo = new Repository(_w.Fx.RepoPath);
        var tip = repo.Lookup<Commit>(_w.MainTip);
        Assert.StartsWith("kodemancer: your answer about the same file", tip.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(tip.Parents.Single().Message, "your answer", StringComparison.Ordinal);
    }
}

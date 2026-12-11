using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-39 review: nothing of the person's is lost or written in the wrong place. A name a pathspec reads as a pattern is written
/// literally (F-01); what a delivery replaces without asking is offered with Restore (F-02); Restore follows the latest answer
/// (F-03); a linked worktree is where the person's files are read and restored (F-04); a Join never sends what it must not (F-06);
/// an answer never applies to another AI version than the one shown; a file changed just before the write is never overwritten.
/// </summary>
public sealed class SameFileSafetyTests : IDisposable
{
    private const string Mine = "# invoicer\n\nCreate and send invoices\nTrack who has paid\nThe end\nSend a reminder when an invoice is late\n";
    private SameFileWorld _w = new();

    public void Dispose() => _w.Dispose();

    private string AiReadme => _w.AiWrites[SameFileWorld.Readme];

    private async Task Asked(string mine = Mine)
    {
        _w.PersonWrites(SameFileWorld.Readme, mine);
        Assert.Equal(HandoffCodes.SameFile, (await _w.Run()).Handoff?.Code);
    }

    [Fact]
    public async Task KeepTheAis_NameLikeAPattern_WrittenLiterally_ThePatternsMatchUntouched_F01()
    {
        _w.Dispose();
        _w = new SameFileWorld(files: new Dictionary<string, string> { ["a[b].txt"] = "one\n", ["ab.txt"] = "two\n" });
        _w.AiWrites.Clear();
        _w.AiWrites["a[b].txt"] = "the AI's\n";
        _w.PersonWrites("a[b].txt", "mine\n");
        _w.PersonWrites("ab.txt", "my uncommitted ab\n");
        Assert.Equal(HandoffCodes.SameFile, (await _w.Run()).Handoff?.Code);
        Assert.Equal("a[b].txt", Assert.Single(_w.Question.Files).Path);
        Assert.True(_w.Answer(SameFileChoice.KeepAi).IsSuccess);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal("the AI's\n", _w.Text("a[b].txt"));
        Assert.Equal("my uncommitted ab\n", _w.Text("ab.txt"));
        using var repo = new Repository(_w.Fx.RepoPath);
        Assert.Equal(FileStatus.ModifiedInWorkdir, repo.RetrieveStatus(new StatusOptions { DisablePathSpecMatch = true, PathSpec = ["ab.txt"] }).Single().State);
        Assert.Equal(FileStatus.Unaltered, repo.RetrieveStatus(new StatusOptions { DisablePathSpecMatch = true, PathSpec = ["a[b].txt"], IncludeUnaltered = true }).Single().State);
    }

    /// <summary>ci/M3-39 (Windows): a checkout written with CRLF, read with core.autocrlf off, is not the person's change.</summary>
    [Fact]
    public async Task Run_OnlyLineEndingsDifferFromTheBase_NotAsked_BackedUpThenDelivered()
    {
        var crlf = Encoding.UTF8.GetBytes(SameFileWorld.Original.Replace("\n", "\r\n", StringComparison.Ordinal));
        _w.PersonWrites(SameFileWorld.Readme, crlf);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal(AiReadme, _w.Text(SameFileWorld.Readme));
        var kept = Assert.Single(_w.Backups.List().Value, b => b.Kind == BackupKind.Replaced);
        Assert.Equal(crlf, _w.Backups.Read(kept.Sha256).Value);
        Assert.True(kept.Shown);
    }

    /// <summary>M3-39 re-review: in a binary file a CR byte is content, not a line ending, so that change is the person's.</summary>
    [Fact]
    public async Task Run_BinaryFileDiffersOnlyInCrBytes_Asked_LeftAsItIs()
    {
        _w.Dispose();
        _w = new SameFileWorld(files: new Dictionary<string, string> { ["data.bin"] = "a\0b\nc\n" });
        _w.AiWrites.Clear();
        _w.AiWrites["data.bin"] = "the AI's\0b\nc\n";
        var mine = Encoding.UTF8.GetBytes("a\0b\r\nc\r\n");
        _w.PersonWrites("data.bin", mine);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        Assert.True(Assert.Single(_w.Question.Files, f => f.Path == "data.bin").Binary);
        Assert.Equal(mine, _w.Bytes("data.bin"));
        Assert.Equal(_w.Start, _w.MainTip);
    }

    [Fact]
    public async Task KeepTheAis_StagedVersionToo_BackedUpShown_RestorePutsItBack_F02()
    {
        _w.PersonWrites(SameFileWorld.Readme, "my staged version\n");
        using (var repo = new Repository(_w.Fx.RepoPath))
            Commands.Stage(repo, SameFileWorld.Readme);
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.KeepAi).IsSuccess);

        Assert.Equal(HandoffCodes.AdvancedCheckout, (await _w.Run()).Handoff?.Code);

        var staged = Assert.Single(_w.Backups.List().Value, b => b.Kind == BackupKind.Staged);
        Assert.True(staged.Shown);
        Assert.Equal("my staged version\n", Encoding.UTF8.GetString(_w.Backups.Read(staged.Sha256).Value));
        Assert.True(_w.Fx.Runner(_w.Options()).RestoreBackup(RunnerFixture.Spec, staged.Id).IsSuccess);
        Assert.Equal("my staged version\n", _w.Text(SameFileWorld.Readme));
    }

    [Fact]
    public async Task Run_UntrackedFileInANestedRepository_IsThePersonsChange_Asked_F02()
    {
        _w.AiWrites["sub/x.txt"] = "the AI's\n";
        Repository.Init(_w.Path("sub"));
        _w.PersonWrites("sub/x.txt", "mine, in my own repository\n");

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        Assert.Contains(_w.Question.Files, f => f.Path == "sub/x.txt");
        Assert.Equal("mine, in my own repository\n", _w.Text("sub/x.txt"));
        Assert.Equal(_w.Start, _w.MainTip);
    }

    [Fact]
    public async Task JoinRefused_AskedAgain_ThenKeepMine_RestoreOffersTheAisVersionOnly_F03()
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);
        _w.Joiner.Answer = _ => new JoinOutcome("", null, "joined");
        Assert.Equal(HandoffCodes.SameFile, (await _w.Run()).Handoff?.Code);
        Assert.Equal(SameFileCodes.JoinFailed, _w.Question.AskedAgain);
        Assert.True(_w.Answer(SameFileChoice.KeepMine).IsSuccess);

        Assert.Equal(HandoffCodes.AdvancedCheckout, (await _w.Run()).Handoff?.Code);

        Assert.Equal(Mine, _w.Text(SameFileWorld.Readme));
        var offered = Assert.Single(_w.Backups.List().Value, b => b.Shown);
        Assert.Equal(BackupKind.Ai, offered.Kind);
    }

    [Fact]
    public async Task LinkedWorktree_AnswerAppliedThere_RestoreWritesThere_ProjectFolderUntouched_F04()
    {
        _w.Dispose();
        _w = new SameFileWorld("trunk");
        var folder = _w.CheckOutInWorktree();
        // ci/M3-39b (Windows): the fixture's checkout may have written CRLF, so "untouched" is these exact bytes, not the text.
        var project = Path.Combine(_w.Fx.RepoPath, SameFileWorld.Readme);
        var projectBefore = File.ReadAllBytes(project);
        await Asked();
        Assert.Equal(folder, _w.Question.RunIn);
        Assert.True(_w.Answer(SameFileChoice.KeepAi).IsSuccess);

        Assert.Equal(HandoffCodes.AdvancedCheckout, (await _w.Run()).Handoff?.Code);

        Assert.Equal(AiReadme, _w.Text(SameFileWorld.Readme));
        var yours = Assert.Single(_w.Backups.List().Value, b => b.Kind == BackupKind.Yours);
        Assert.Equal(folder, yours.Folder);
        Assert.True(_w.Fx.Runner(_w.Options()).RestoreBackup(RunnerFixture.Spec, yours.Id).IsSuccess);
        Assert.Equal(Encoding.UTF8.GetBytes(Mine), _w.Bytes(SameFileWorld.Readme)); // the person's exact bytes back
        Assert.Equal(projectBefore, File.ReadAllBytes(project));
    }

    [Fact]
    public async Task JoinBoth_ASecretInAVersion_NeverSentToTheJoiner_AskedAgain_F06()
    {
        await Asked(Mine + "token: sk-" + "ant-" + new string('q', 24) + "\n");
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);

        var report = await _w.Run();

        Assert.Empty(_w.Joiner.Calls);
        Assert.Contains(report.Warnings, w => w.Code == SameFileCodes.JoinWithheld);
        Assert.Equal(SameFileCodes.JoinWithheld, _w.Question.AskedAgain);
        Assert.False(_w.Question.Files[0].CanJoin); // never offered again for this file
        Assert.Equal(SameFileCodes.InvalidAnswer, _w.Answer(SameFileChoice.Join).Error.Code);
        Assert.Equal(_w.Start, _w.MainTip);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JoinBoth_TooLargeOrNotText_NeverSentToTheJoiner_AskedAgain_F06(bool large)
    {
        var text = large ? Mine + new string('x', SameFileLimits.JoinBytes) + "\n" : Mine;
        byte[] bytes = large ? Encoding.UTF8.GetBytes(text) : [.. Encoding.UTF8.GetBytes(Mine), 0xC3, 0x28, (byte)'\n']; // an invalid UTF-8 pair
        _w.PersonWrites(SameFileWorld.Readme, bytes);
        Assert.Equal(HandoffCodes.SameFile, (await _w.Run()).Handoff?.Code);
        Assert.True(_w.Answer(SameFileChoice.Join).IsSuccess);

        await _w.Run();

        Assert.Empty(_w.Joiner.Calls);
        Assert.Equal(large ? SameFileCodes.JoinTooLarge : SameFileCodes.JoinNotText, _w.Question.AskedAgain);
        Assert.False(_w.Question.Files[0].CanJoin);
        Assert.Equal(bytes, _w.Bytes(SameFileWorld.Readme));
    }

    [Fact]
    public async Task KeepTheAis_FeatureMovedAfterTheAnswer_NeverAppliedToTheNewVersion_AskedAgain()
    {
        await Asked();
        var shown = _w.Question.Tip;
        Assert.True(_w.Answer(SameFileChoice.KeepAi).IsSuccess);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _w.Run(_w.KilledAt(RunnerCrashPoints.BeforeSameFileWritten)));
        var newer = GitFileCommit.Create(_w.Fx.Main, shown, new Dictionary<string, byte[]> { [SameFileWorld.Readme] = Encoding.UTF8.GetBytes("a newer AI version\n") },
            "newer\n", Tests.Git.Worktrees.WorktreeFixture.Identity, DateTimeOffset.UnixEpoch).Value;
        Assert.True(GitRefs.AdvanceFromExpected(_w.Fx.Main, RunnerFixture.BaseRef, shown, newer, "test", Tests.Git.Worktrees.WorktreeFixture.Identity).IsSuccess);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.SameFile, report.Handoff?.Code);
        Assert.Equal((newer, SameFileStage.Asked), (_w.Question.Tip, _w.Question.Stage));
        Assert.Equal(Mine, _w.Text(SameFileWorld.Readme));
        Assert.Equal(_w.Start, _w.MainTip);
    }

    [Fact]
    public async Task KeepTheAis_FeatureMovedElsewhereAfterTheAnswer_TheAnswerStillHolds_Delivered()
    {
        await Asked();
        var shown = _w.Question.Tip;
        Assert.True(_w.Answer(SameFileChoice.KeepAi).IsSuccess);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _w.Run(_w.KilledAt(RunnerCrashPoints.BeforeSameFileWritten)));
        var fix = GitFileCommit.Create(_w.Fx.Main, shown, new Dictionary<string, byte[]> { ["fix.txt"] = Encoding.UTF8.GetBytes("a later fix\n") },
            "fix\n", Tests.Git.Worktrees.WorktreeFixture.Identity, DateTimeOffset.UnixEpoch).Value;
        Assert.True(GitRefs.AdvanceFromExpected(_w.Fx.Main, RunnerFixture.BaseRef, shown, fix, "test", Tests.Git.Worktrees.WorktreeFixture.Identity).IsSuccess);

        var report = await _w.Run();

        Assert.Equal(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal(AiReadme, _w.Text(SameFileWorld.Readme));
        Assert.Equal("a later fix\n", _w.Text("fix.txt"));
    }

    [Fact]
    public async Task KeepTheAis_FileChangedJustBeforeTheWrite_NothingOverwritten_AskedAboutTheNewVersion()
    {
        await Asked();
        Assert.True(_w.Answer(SameFileChoice.KeepAi).IsSuccess);
        var options = _w.Options() with
        {
            CrashPoint = p =>
            {
                if (p == RunnerCrashPoints.BeforeSameFileWritten)
                    _w.PersonWrites(SameFileWorld.Readme, Mine + "typed meanwhile\n");
            },
        };

        var report = await _w.Run(options);

        Assert.NotEqual(HandoffCodes.AdvancedCheckout, report.Handoff?.Code);
        Assert.Equal(Mine + "typed meanwhile\n", _w.Text(SameFileWorld.Readme));
        Assert.Equal(_w.Start, _w.MainTip);
        Assert.Equal(HandoffCodes.SameFile, (await _w.Run()).Handoff?.Code);
        Assert.Equal(AtomicFile.Hash(Encoding.UTF8.GetBytes(Mine + "typed meanwhile\n")), _w.Question.Files[0].Mine!.Sha256);
    }
}

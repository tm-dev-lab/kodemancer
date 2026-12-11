using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-00a, frames S3 and S3b: what a folder is, and "Create Git repository here…" running exactly two commands.</summary>
public sealed class GitRepositoryCreatorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("km-gitinit-").FullName;
    private readonly RecordingRunner _runner = new();

    private string NotesFolder()
    {
        var notes = Path.Combine(_dir, "notes");
        Directory.CreateDirectory(notes);
        File.WriteAllText(Path.Combine(notes, "todo.txt"), "milk\n");
        return notes;
    }

    [Fact]
    public void Check_EachKindOfFolder_IsNamed()
    {
        using var repo = AppFixtures.Base();
        var notes = NotesFolder();

        Assert.Equal(FolderCheck.Repository, ProjectOpener.Check(repo.Root));
        Assert.Equal(FolderCheck.NotGit, ProjectOpener.Check(notes));
        Assert.Equal(FolderCheck.NotFound, ProjectOpener.Check(Path.Combine(_dir, "missing")));
        Assert.Equal(FolderCheck.InsideRepository, ProjectOpener.Check(repo.PathOf(".kodemancer/specs")));
    }

    [Fact]
    public void FolderName_IsTheLastSegment() => Assert.Equal("notes", ProjectOpener.FolderName(Path.Combine(_dir, "notes") + Path.DirectorySeparatorChar));

    [Fact]
    public async Task CreateAsync_IdentitySet_RunsInitThenTheEmptyCommitOnly()
    {
        var notes = NotesFolder();

        var created = await new GitRepositoryCreator(_runner).CreateAsync(notes);

        Assert.True(created.IsSuccess);
        Assert.Equal(["config --get user.name", "config --get user.email", "init", "commit --allow-empty -m Initial commit"],
            _runner.Runs.Select(r => r.Args));
        Assert.All(_runner.Runs, r => Assert.Equal(("git", notes), (r.Program, r.Folder)));
    }

    [Fact]
    public async Task CreateAsync_NoEmail_IsIdentityMissingBeforeAnythingIsWritten()
    {
        var notes = NotesFolder();
        _runner.Answer = args => args.Contains("user.email") ? new ProcessOutcome(1, string.Empty) : new ProcessOutcome(0, "someone\n");

        var created = await new GitRepositoryCreator(_runner).CreateAsync(notes);

        Assert.Equal(ShellCodes.GitIdentityMissing, created.Error.Code);
        Assert.DoesNotContain(_runner.Runs, r => r.Args is "init" || r.Args.StartsWith("commit", StringComparison.Ordinal));
        Assert.All(_runner.Runs, r => Assert.StartsWith("config --get", r.Args, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateAsync_GitMissing_IsGitNotFound()
    {
        _runner.Answer = _ => null;

        Assert.Equal(ShellCodes.GitNotFound, (await new GitRepositoryCreator(_runner).CreateAsync(NotesFolder())).Error.Code);
    }

    [Fact]
    public async Task CreateAsync_InitFails_IsGitInitFailedWithGitsWords()
    {
        _runner.Answer = args => args[0] == "init" ? new ProcessOutcome(128, "fatal: cannot mkdir .git\n") : new ProcessOutcome(0, "x");

        var created = await new GitRepositoryCreator(_runner).CreateAsync(NotesFolder());

        Assert.Equal((ShellCodes.GitInitFailed, "fatal: cannot mkdir .git"), (created.Error.Code, created.Error.Detail));
        Assert.DoesNotContain(_runner.Runs, r => r.Args.StartsWith("commit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CreateAsync_ARepositoryOrASubfolder_IsRefusedWithoutRunningGit()
    {
        using var repo = AppFixtures.Base();
        var creator = new GitRepositoryCreator(_runner);

        Assert.Equal(ShellCodes.GitInitRefused, (await creator.CreateAsync(repo.Root)).Error.Code);
        Assert.Equal(ShellCodes.GitInitRefused, (await creator.CreateAsync(repo.PathOf(".kodemancer"))).Error.Code);
        Assert.Empty(_runner.Runs);
    }

    [Fact]
    public async Task CreateAsync_CommitFailsAfterInit_IsGitCommitFailedAndTheRepositoryStays()
    {
        var notes = NotesFolder();
        _runner.Effective = true;
        _runner.Answer = args => args[0] switch
        {
            "config" => new ProcessOutcome(0, "someone\n"),
            "commit" => new ProcessOutcome(1, "error: gpg failed to sign the data\n"),
            _ => new ProcessOutcome(0, string.Empty),
        };

        var created = await new GitRepositoryCreator(_runner).CreateAsync(notes);

        Assert.Equal((ShellCodes.GitCommitFailed, "error: gpg failed to sign the data"), (created.Error.Code, created.Error.Detail));
        Assert.Equal(FolderCheck.Repository, ProjectOpener.Check(notes));
    }

    [Fact]
    public async Task CommitAsync_UnbornRepository_ChecksTheIdentityThenRunsOnlyTheCommit()
    {
        var notes = NotesFolder();
        LibGit2Sharp.Repository.Init(notes);
        _runner.Effective = true;

        var committed = await new GitRepositoryCreator(_runner).CommitAsync(notes);

        Assert.True(committed.IsSuccess);
        Assert.Equal(["config --get user.name", "config --get user.email", "commit --allow-empty -m Initial commit"], _runner.Runs.Select(r => r.Args));
    }

    [Fact]
    public async Task CommitAsync_IdentityMissing_RunsNoCommit()
    {
        var notes = NotesFolder();
        LibGit2Sharp.Repository.Init(notes);
        _runner.Answer = args => new ProcessOutcome(args[0] == "config" ? 1 : 0, string.Empty);

        var committed = await new GitRepositoryCreator(_runner).CommitAsync(notes);

        Assert.Equal(ShellCodes.GitIdentityMissing, committed.Error.Code);
        Assert.All(_runner.Runs, r => Assert.StartsWith("config --get", r.Args, StringComparison.Ordinal));
    }

    [Fact]
    public async Task CommitAsync_NotARepositoryOrAlreadyCommitted_IsRefusedWithoutRunningGit()
    {
        using var repo = AppFixtures.Base();
        var creator = new GitRepositoryCreator(_runner);

        Assert.Equal(ShellCodes.GitCommitRefused, (await creator.CommitAsync(NotesFolder())).Error.Code);
        Assert.Equal(ShellCodes.GitCommitRefused, (await creator.CommitAsync(repo.Root)).Error.Code);
        Assert.Equal(ShellCodes.GitCommitRefused, (await creator.CommitAsync(repo.PathOf(".kodemancer"))).Error.Code);
        Assert.Empty(_runner.Runs);
    }

    [Fact]
    public async Task CreateAsync_CallerCanceled_IsGitCanceledNotAFailure()
    {
        _runner.Answer = args => args[0] == "init" ? new ProcessOutcome(-1, "git was stopped", ProcessEnd.Canceled) : new ProcessOutcome(0, "x");

        var created = await new GitRepositoryCreator(_runner).CreateAsync(NotesFolder());

        Assert.Equal(ShellCodes.GitCanceled, created.Error.Code);
        Assert.DoesNotContain(_runner.Runs, r => r.Args.StartsWith("commit", StringComparison.Ordinal));
    }

    /// <summary>The real git through the real runner, with an isolated identity: one empty commit, files untracked.</summary>
    [Fact]
    public async Task CreateAsync_RealGit_OneEmptyCommitAndFilesStayUntracked()
    {
        if (!IsolatedGit.Available())
            return; // the CI images have git; a machine without it still runs the scripted tests above
        var notes = NotesFolder();
        var runner = new SystemProcessRunner(environment: IsolatedGit.Environment(_dir, identity: true));

        var created = await new GitRepositoryCreator(runner).CreateAsync(notes);

        Assert.True(created.IsSuccess, created.IsSuccess ? null : created.Error.ToString());
        Assert.Equal(FolderCheck.Repository, ProjectOpener.Check(notes));
        var log = await runner.RunAsync("git", ["log", "--format=%s", "--name-only"], notes, default);
        Assert.Equal("Initial commit", log!.Output.Trim());
        var status = await runner.RunAsync("git", ["status", "--porcelain"], notes, default);
        Assert.Equal("?? todo.txt", status!.Output.Trim());
    }

    [Fact]
    public async Task CreateAsync_RealGitWithoutIdentity_CreatesNothing()
    {
        if (!IsolatedGit.Available())
            return;
        var notes = NotesFolder();
        var runner = new SystemProcessRunner(environment: IsolatedGit.Environment(_dir, identity: false));

        var created = await new GitRepositoryCreator(runner).CreateAsync(notes);

        Assert.Equal(ShellCodes.GitIdentityMissing, created.Error.Code);
        Assert.False(Directory.Exists(Path.Combine(notes, ".git")));
    }

    /// <summary>DLV-087: GIT_DIR and GIT_WORK_TREE in the app's environment do not move the repository or the commit.</summary>
    [Fact]
    public async Task CreateAsync_RealGitWithRedirectVariables_LandsInTheChosenFolder_DLV087()
    {
        if (!IsolatedGit.Available())
            return;
        var notes = NotesFolder();
        var elsewhere = Directory.CreateDirectory(Path.Combine(_dir, "elsewhere")).FullName;
        var environment = IsolatedGit.Environment(_dir, identity: true);
        environment["GIT_DIR"] = Path.Combine(elsewhere, ".git");
        environment["GIT_WORK_TREE"] = elsewhere;
        environment["GIT_INDEX_FILE"] = Path.Combine(elsewhere, "index");
        var runner = new SystemProcessRunner(environment: environment);

        var created = await new GitRepositoryCreator(runner).CreateAsync(notes);

        Assert.True(created.IsSuccess, created.IsSuccess ? null : created.Error.ToString());
        Assert.True(Directory.Exists(Path.Combine(notes, ".git")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
        var log = await runner.RunAsync("git", ["log", "--format=%s"], notes, default);
        Assert.Equal("Initial commit", log!.Output.Trim());
    }

    public void Dispose() => TempTree.Delete(_dir);
}

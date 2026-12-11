using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>The window's flows (M3-00a S1-S7) with fakes: what is on screen after each step, by its scene word.</summary>
public sealed class ShellViewModelTests : IDisposable
{
    private readonly ShellHarness _h = new();

    [Fact]
    public async Task Initialize_NoPath_IsTheStartScreen()
    {
        using var shell = _h.Shell();

        await shell.InitializeAsync();

        Assert.Equal((ShellPage.Start, "start"), (shell.Page, shell.SceneState));
        Assert.Equal(ShellText.NoProjectOpen, shell.TitleProject);
        Assert.Equal(ChipKind.Hidden, shell.Chip.Kind);
        Assert.False(shell.CanNavigate(ShellPage.Board));
        Assert.True(shell.CanNavigate(ShellPage.Settings));
    }

    [Fact]
    public async Task Initialize_PathOnTheCommandLine_OpensItOnTheBoard()
    {
        using var repo = AppFixtures.Live();
        using var shell = _h.Shell(LaunchOptions.Default with { Path = repo.Root, SpendCapUsd = 15.00m });

        await shell.InitializeAsync();

        Assert.Equal((ShellPage.Board, "board:content"), (shell.Page, shell.SceneState));
        Assert.Equal(("invoicer", "Building"), (shell.TitleProject, shell.Chip.Text));
        Assert.EndsWith("/ $15.00", shell.Chip.Spend, StringComparison.Ordinal);
        Assert.Equal("main", shell.Branch);
    }

    [Fact]
    public async Task OpenPath_Repository_IsRememberedNewestFirst()
    {
        using var live = AppFixtures.Live();
        using var other = AppFixtures.Base();
        using var shell = _h.Shell();

        await shell.OpenPathAsync(other.Root);
        _h.Time.Advance(TimeSpan.FromMinutes(1));
        await shell.OpenPathAsync(live.Root);

        Assert.Equal([live.Root, other.Root], new RecentProjectsStore(_h.DataDir).Load().Select(r => r.Path));
    }

    [Fact]
    public async Task OpenPath_HoldLoading_ShowsTheSkeletonOnlyAfter300ms()
    {
        using var repo = AppFixtures.Live();
        using var shell = _h.Shell(LaunchOptions.Default with { HoldLoading = true });

        await shell.OpenPathAsync(repo.Root);
        Assert.Equal("board:opening", shell.SceneState);
        Assert.Equal(new TitleChip(ChipKind.Spinner, "Opening invoicer", null, null), shell.Chip);
        Assert.Equal(ShellText.Checking, shell.NeedsYou.Text);

        _h.Time.Advance(TimeSpan.FromMilliseconds(299));
        Assert.False(shell.Board.ShowSkeleton);
        _h.Time.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal("board:loading", shell.SceneState);
        Assert.True(shell.Board.ShowSkeleton);
    }

    [Fact]
    public async Task OpenPath_NoDeliveryFolderWithCode_OffersTheAnalysis()
    {
        using var repo = AppFixtures.Ledgerly();
        using var shell = _h.Shell();

        await shell.OpenPathAsync(repo.Root);

        // M3-23: a repository with code and no feature gets the offer; without an AI service it says one is needed.
        Assert.Equal("board:intake-no-service", shell.SceneState);
        Assert.Equal("ledgerly · new to Kodemancer", shell.Board.Subtitle);
        Assert.True(shell.Board.NewFeatureCommand.CanExecute(null));
    }

    [Fact]
    public async Task OpenPath_DamagedState_RebuiltFromGitOnOpen_CopyKept_M3_36()
    {
        using var repo = ShellStatusTests.Damaged();
        var damaged = File.ReadAllText(repo.PathOf(".kodemancer/state/012.json"));
        using var shell = _h.Shell();

        await shell.OpenPathAsync(repo.Root);

        Assert.NotEqual("board:error", shell.SceneState);
        Assert.NotEqual(ChipKind.Error, shell.Chip.Kind);
        var copy = Assert.Single(Directory.GetFiles(repo.PathOf(".kodemancer/state"), "012.json.damaged-*"));
        Assert.Equal(damaged, File.ReadAllText(copy));
    }

    [Fact]
    public async Task OpenPath_StateFromANewerApp_ShowsTheCardAndOpensItsFolder()
    {
        using var repo = ShellStatusTests.Newer();
        using var shell = _h.Shell();

        await shell.OpenPathAsync(repo.Root);
        shell.Board.OpenStateFolderCommand.Execute(null);

        Assert.Equal("board:error", shell.SceneState);
        Assert.Equal(ChipKind.Error, shell.Chip.Kind);
        Assert.Equal([repo.PathOf(".kodemancer/state")], _h.Launcher.Opened);
    }

    [Fact]
    public async Task OpenPath_NotAGitRepository_StaysOnStartWithTheCard()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_h.DataDir, "notes")).FullName;
        using var shell = _h.Shell();

        await shell.OpenPathAsync(notes);

        Assert.Equal((ShellPage.Start, "start:not-git"), (shell.Page, shell.SceneState));
        Assert.Equal(new OpenFailure(notes, ShellCodes.NotAGitRepository, CanCreateGit: true), shell.Start.Failure);
        Assert.Empty(new RecentProjectsStore(_h.DataDir).Load());
        Assert.False(Directory.Exists(Path.Combine(notes, ".git")));
    }

    [Fact]
    public async Task OpenPath_MissingFolder_IsFolderNotFound()
    {
        using var shell = _h.Shell();

        await shell.OpenPathAsync(Path.Combine(_h.DataDir, "gone"));

        Assert.Equal("start:folder-not-found", shell.SceneState);
        Assert.False(shell.Start.Failure!.CanCreateGit);
    }

    [Fact]
    public async Task OpenPath_ASubfolderOfARepository_IsRefusedWithoutTheOffer()
    {
        using var repo = AppFixtures.Base();
        using var shell = _h.Shell();

        await shell.OpenPathAsync(repo.PathOf(".kodemancer"));

        Assert.Equal("start:inside-git", shell.SceneState);
        shell.Start.ShowCreateGitCommand.Execute(null);
        Assert.False(shell.Start.IsCreateGitOpen);
    }

    [Fact]
    public async Task CreateGit_Confirmed_RunsTheTwoCommandsAndOpensTheNewProject()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_h.DataDir, "notes")).FullName;
        _h.Runner.Effective = true;
        using var shell = _h.Shell();
        await shell.OpenPathAsync(notes);

        shell.Start.ShowCreateGitCommand.Execute(null);
        Assert.Equal(("start:create-git", "Create a Git repository in notes?"), (shell.SceneState, shell.Start.CreateGitTitle));
        Assert.Empty(_h.Runner.Runs); // nothing runs before the confirmation
        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);

        Assert.Equal(["init", "commit --allow-empty -m Initial commit"],
            _h.Runner.Runs.Select(r => r.Args).Where(a => !a.StartsWith("config", StringComparison.Ordinal)));
        Assert.Equal((ShellPage.Board, "board:new-project"), (shell.Page, shell.SceneState));
        Assert.False(shell.Start.IsCreateGitOpen);
    }

    /// <summary>M3-38: no Git name or email: the form, never a command; Cancel writes nothing; Save writes them, then creates.</summary>
    [Fact]
    public async Task CreateGit_NoIdentity_ShowsTheForm_CancelWritesNothing_SaveWritesThenCreates()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_h.DataDir, "notes")).FullName;
        _h.Runner.Effective = true;
        var saved = false;
        _h.Runner.Answer = args =>
        {
            if (args is ["config", "--global", "--", ..])
                saved = true;
            return args[0] != "config" || saved ? new ProcessOutcome(0, "Ana Souza\n") : new ProcessOutcome(1, string.Empty);
        };
        using var shell = _h.Shell();
        await shell.OpenPathAsync(notes);
        shell.Start.ShowCreateGitCommand.Execute(null);

        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);

        Assert.Equal("start:identity-missing", shell.SceneState);
        Assert.Equal(IdentityText.CancelNoteRepository, shell.Start.IdentityForm.CancelNote);
        Assert.Empty(_h.Clipboard.Texts);
        shell.Start.IdentityForm.CancelCommand.Execute(null);
        Assert.Equal("start:not-git", shell.SceneState);
        Assert.DoesNotContain(_h.Runner.Runs, r => r.Args is "init" || r.Args.StartsWith("config --global", StringComparison.Ordinal));

        shell.Start.ShowCreateGitCommand.Execute(null);
        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);
        shell.Start.IdentityForm.Name = "Ana Souza";
        shell.Start.IdentityForm.Email = "ana@invoicer.app";
        await shell.Start.IdentityForm.SaveCommand.ExecuteAsync(null);
        await WaitFor(() => shell.SceneState == "board:new-project");

        Assert.Equal(["config --global -- user.name Ana Souza", "config --global -- user.email ana@invoicer.app"],
            _h.Runner.Runs.Select(r => r.Args).Where(a => a.StartsWith("config --global --", StringComparison.Ordinal) && !a.Contains("--get", StringComparison.Ordinal)));
        Assert.Contains(_h.Runner.Runs, r => r.Args == "init");
        Assert.Equal("board:new-project", shell.SceneState);
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }

    /// <summary>F-02: init worked, the commit did not: the dialog says so, and Try again makes only the commit.</summary>
    [Fact]
    public async Task CreateGit_CommitFails_SaysTheRepositoryExistsAndTryAgainRunsOnlyTheCommit()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_h.DataDir, "notes")).FullName;
        _h.Runner.Effective = true;
        var commitWorks = false;
        _h.Runner.Answer = args => args[0] switch
        {
            "config" => new ProcessOutcome(0, "someone\n"),
            "commit" when !commitWorks => new ProcessOutcome(1, "error: gpg failed to sign the data\n"),
            _ => new ProcessOutcome(0, string.Empty),
        };
        using var shell = _h.Shell();
        await shell.OpenPathAsync(notes);
        shell.Start.ShowCreateGitCommand.Execute(null);

        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);

        Assert.Equal("start:commit-pending", shell.SceneState);
        Assert.Equal((true, ShellText.TryAgain, ShellCodes.GitCommitFailed), (shell.Start.CommitPending, shell.Start.PrimaryActionText, shell.Start.CreateError!.Code));
        Assert.Null(shell.Start.OtherError);
        Assert.True(Directory.Exists(Path.Combine(notes, ".git")));

        // Cancel and reopen the dialog: still the missing commit, never "Create repository" again.
        shell.Start.CloseCreateGitCommand.Execute(null);
        shell.Start.ShowCreateGitCommand.Execute(null);
        Assert.Equal("start:commit-pending", shell.SceneState);

        _h.Runner.Clear();
        commitWorks = true;
        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);

        Assert.Equal(["config --get user.name", "config --get user.email", "commit --allow-empty -m Initial commit"], _h.Runner.Runs.Select(r => r.Args));
        Assert.Equal((ShellPage.Board, "board:new-project"), (shell.Page, shell.SceneState));
        Assert.False(shell.Start.CommitPending);
    }

    [Fact]
    public async Task CreateGit_RetryWithoutIdentity_RunsNoCommitAndSaysTheRepositoryWasCreated()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_h.DataDir, "notes")).FullName;
        _h.Runner.Effective = true;
        var identity = true;
        _h.Runner.Answer = args => args[0] switch
        {
            "config" => identity ? new ProcessOutcome(0, "someone\n") : new ProcessOutcome(1, string.Empty),
            "commit" => new ProcessOutcome(1, "fatal: hook refused\n"),
            _ => new ProcessOutcome(0, string.Empty),
        };
        using var shell = _h.Shell();
        await shell.OpenPathAsync(notes);
        shell.Start.ShowCreateGitCommand.Execute(null);
        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);
        _h.Runner.Clear();
        identity = false;

        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);

        Assert.Equal("start:identity-missing", shell.SceneState);
        Assert.All(_h.Runner.Runs, r => Assert.StartsWith("config --get", r.Args, StringComparison.Ordinal));
        Assert.True(shell.Start.CommitPending);
    }

    /// <summary>A repository made in a terminal behind the open dialog: Create repository opens it, never a dead-end retry.</summary>
    [Fact]
    public async Task CreateGit_FolderBecameARepositoryMeanwhile_OpensItInstead()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_h.DataDir, "notes")).FullName;
        using var shell = _h.Shell();
        await shell.OpenPathAsync(notes);
        shell.Start.ShowCreateGitCommand.Execute(null);
        CommitByHand(notes, init: true);

        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);

        Assert.Empty(_h.Runner.Runs);
        Assert.Equal((ShellPage.Board, false), (shell.Page, shell.Start.CommitPending));
    }

    [Fact]
    public async Task CreateGit_FirstCommitMadeByHandMeanwhile_TryAgainOpensIt()
    {
        var notes = Directory.CreateDirectory(Path.Combine(_h.DataDir, "notes")).FullName;
        _h.Runner.Effective = true;
        _h.Runner.Answer = args => args[0] == "commit" ? new ProcessOutcome(1, "fatal: hook refused\n") : new ProcessOutcome(0, "someone\n");
        using var shell = _h.Shell();
        await shell.OpenPathAsync(notes);
        shell.Start.ShowCreateGitCommand.Execute(null);
        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);
        Assert.True(shell.Start.CommitPending);
        CommitByHand(notes, init: false);
        _h.Runner.Clear();

        await shell.Start.CreateRepositoryCommand.ExecuteAsync(null);

        Assert.Empty(_h.Runner.Runs);
        Assert.Equal((ShellPage.Board, false), (shell.Page, shell.Start.CommitPending));
    }

    private static void CommitByHand(string folder, bool init)
    {
        if (init)
            LibGit2Sharp.Repository.Init(folder);
        using var repo = new LibGit2Sharp.Repository(folder);
        var sig = new LibGit2Sharp.Signature("Me", "me@example.invalid", DateTimeOffset.UnixEpoch);
        repo.Commit("Initial commit", sig, sig, new LibGit2Sharp.CommitOptions { AllowEmptyCommit = true });
    }

    [Fact]
    public async Task Navigate_AndBack_FollowsHistoryAndSkipsPagesThatNeedAProject()
    {
        using var repo = AppFixtures.Base();
        using var shell = _h.Shell();
        shell.Navigate(ShellPage.Conversation);
        Assert.Equal(ShellPage.Start, shell.Page);

        await shell.OpenPathAsync(repo.Root);
        shell.Navigate(ShellPage.Review);
        shell.Navigate(ShellPage.Settings);
        shell.GoBackCommand.Execute(null);

        // M3-12: the Review page reports its own word (nothing is delivered on the base project).
        Assert.Equal((ShellPage.Review, "review:empty"), (shell.Page, shell.SceneState));
    }

    [Fact]
    public async Task OpenSettingsFromTheChecklist_IsTheSettingsPage()
    {
        using var shell = _h.Shell();
        await shell.InitializeAsync();

        shell.Start.OpenSettingsCommand.Execute(null);

        Assert.Equal(ShellPage.Settings, shell.Page);
    }

    [Fact]
    public async Task Settings_OpensWithThePageAndReportsItsScene_M3_15()
    {
        using var shell = _h.Shell();
        await shell.InitializeAsync();

        shell.Navigate(ShellPage.Settings);
        await shell.Settings.Loading;

        Assert.Equal("settings:empty", shell.SceneState); // the inert services: no AI service yet, nothing read from the user's folders
        Assert.False(shell.IsModalOpen);
        var left = 0;
        shell.Settings.Left += () => left++;
        shell.Navigate(ShellPage.Start);
        Assert.Equal(1, left); // review F-02: the view empties its key boxes when the page is left
    }

    [Fact]
    public void SetTheme_AppliedAndSavedForTheNextStart_M3_15()
    {
        using var shell = _h.Shell();

        Assert.True(shell.SetTheme(ThemeChoice.Light).IsSuccess);

        Assert.Equal(ThemeChoice.Light, shell.Preferences.Theme);
        Assert.Equal(ThemeChoice.Light, AppPreferences.Load(_h.DataDir).Theme);
    }

    [Fact]
    public void SetReducedMotion_IsSavedForTheNextStartButTheCommandLineIsNot()
    {
        using var shell = _h.Shell(LaunchOptions.Default with { Theme = ThemeChoice.Light });

        Assert.True(shell.SetReducedMotion(true).IsSuccess);

        Assert.True(shell.Preferences.ReducedMotion);
        Assert.Equal(new AppPreferences(ThemeChoice.Dark, ReducedMotion: true), AppPreferences.Load(_h.DataDir));
    }

    [Fact]
    public async Task CloseProject_StopsTheFeedAndClearsTheTitleBar()
    {
        using var repo = AppFixtures.Live();
        using var shell = _h.Shell();
        await shell.OpenPathAsync(repo.Root);

        shell.CloseProject();

        Assert.Equal((false, null, ChipKind.Hidden), (shell.HasProject, shell.Branch, shell.Chip.Kind));
        Assert.Equal(NeedsYouSummary.Nothing, shell.NeedsYou);
    }

    public void Dispose() => _h.Dispose();
}

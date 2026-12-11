using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;
using LibGit2Sharp;

namespace Kodemancer.Presentation.Tests.Review;

/// <summary>M3-12: the page's states, toggles, the Proof moment and Open in editor, with fakes only.</summary>
public sealed partial class ReviewViewModelTests
{
    private static readonly ReviewTarget T03 = new("012", "T03");
    private static readonly ReviewTarget T04 = new("012", "T04");

    private sealed class Harness
    {
        public FakeClipboard Clipboard { get; } = new();

        public List<(string Path, OpenVerb Verb)> Opened { get; } = [];

        public bool OpenWorks { get; set; } = true;

        public int BoardOpened { get; private set; }

        public ManualTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 10, 14, 20, 0, TimeSpan.Zero));

        /// <summary>Set to hold every page read (the catalog call each load makes first, off the UI thread) until it opens.</summary>
        public ManualResetEventSlim? LoadGate { get; set; }

        public ReviewViewModel Create(Kodemancer.Presentation.Session.IUiDispatcher? dispatcher = null) => new(new ReviewDeps(dispatcher ?? new InlineDispatcher(), Clipboard, new Opener(this),
            Time, model =>
            {
                if (model.Length == 0)
                    LoadGate?.Wait();
                return null;
            }, () => BoardOpened++));

        private sealed class Opener(Harness h) : IFileOpener
        {
            public bool Open(string path, OpenVerb verb)
            {
                h.Opened.Add((path, verb));
                return h.OpenWorks;
            }
        }
    }

    [Fact]
    public void Follow_NoTaskToReview_IsEmpty_AndOpenTheBoardGoesThere()
    {
        using var repo = AppFixtures.Base();
        var h = new Harness();
        using var vm = h.Create();

        vm.Follow(repo.Root, AppFixtures.Read(repo));
        vm.OpenBoardCommand.Execute(null);

        Assert.Equal(ReviewState.Empty, vm.State);
        Assert.Equal("review:empty", vm.SceneWord);
        Assert.Equal(1, h.BoardOpened);
    }

    [Fact]
    public async Task OpenAsync_DeliveredTask_ShowsThePage_WithTheChangesClosedAndReady()
    {
        using var repo = AppFixtures.Review();
        using var vm = new Harness().Create();

        await vm.OpenAsync(repo.Root, T03);

        Assert.Equal(ReviewState.Content, vm.State);
        Assert.Equal("review:content", vm.SceneWord); // OpenAsync completes once the counts are read too
        Assert.False(vm.ChangesOpen);
        Assert.Equal(DiffState.Ready, vm.DiffState);
        Assert.Equal("3 files · +" + vm.Files.Sum(f => int.Parse(f.Added[1..], System.Globalization.CultureInfo.InvariantCulture)) + " −"
            + vm.Files.Sum(f => int.Parse(f.Deleted[1..], System.Globalization.CultureInfo.InvariantCulture)), vm.Counts);
        Assert.True(vm.Files[0].Selected);
        Assert.NotEmpty(vm.UnifiedRows);
    }

    [Fact]
    public async Task Toggles_SwitchTheSceneWordAndLabels()
    {
        using var repo = AppFixtures.Review();
        using var vm = new Harness().Create();
        await vm.OpenAsync(repo.Root, T03);

        vm.ToggleChangesCommand.Execute(null);
        Assert.Equal(("review:changes", ReviewText.HideChanges, ReviewText.SideBySide), (vm.SceneWord, vm.ChangesLabel, vm.ViewLabel));
        vm.ToggleViewCommand.Execute(null);
        Assert.Equal(("review:side-by-side", ReviewText.OneColumn), (vm.SceneWord, vm.ViewLabel));
        vm.ToggleVerdictDetailsCommand.Execute(null);
        Assert.Equal(ReviewText.HideDetails, vm.VerdictDetailsLabel);

        vm.SelectFileCommand.Execute(1);
        Assert.True(vm.Files[1].Selected);
        Assert.False(vm.Files[0].Selected);
        Assert.NotEmpty(vm.SideRows);
    }

    [Fact]
    public async Task Files_AFileThePersonAllowed_IsMarkedAllowedByYou_M3_34()
    {
        using var repo = AppFixtures.ReviewApproved();
        using var vm = new Harness().Create();

        await vm.OpenAsync(repo.Root, T04); // M3-37: a Guided task, tested and approved (was the Supervised wait)
        await WaitFor(() => vm.SceneWord == "review:content"); // after the counts

        var allowed = vm.Files.Single(f => f.Path == "web/src/strings.ts");
        Assert.Equal(ReviewText.AllowedByYou, allowed.Allowed);
        Assert.EndsWith(", allowed by you", allowed.AutomationName, StringComparison.Ordinal);
        Assert.Equal(string.Empty, vm.Files.Single(f => f.Path == "web/src/InvoiceList.tsx").Allowed);
    }

    [Fact]
    public async Task Follow_WhileThePageIsRead_KeepsItsTask()
    {
        using var review = AppFixtures.Review();
        using var vm = new Harness().Create();
        vm.Follow(review.Root, AppFixtures.Read(review, AppFixtures.Options(lockAlive: false)));
        await WaitFor(() => vm.SceneWord == "review:content");
        vm.IsShown = true;
        vm.ToggleChangesCommand.Execute(null);

        // Same root, a snapshot whose default task is another one (T03's card gone, so an earlier delivered task is last): the
        // reader keeps T03.
        var snapshot = AppFixtures.Read(review, AppFixtures.Options(lockAlive: false));
        var moved = snapshot with { Active = snapshot.Active! with { Cards = [.. snapshot.Active.Cards.Where(c => c.TaskId != "T03")] } };
        var other = ReviewReader.Pick(moved);
        Assert.NotNull(other);
        Assert.NotEqual(T03, other);
        vm.Follow(review.Root, moved);
        Assert.Equal(T03, vm.Target);
        Assert.True(vm.ChangesOpen);

        vm.IsShown = false;
        vm.Follow(review.Root, moved);
        Assert.Equal(other, vm.Target);
    }

    [Fact]
    public async Task ProofMoment_FiresOnlyWhenTheTaskOnScreenBecomesDelivered()
    {
        using var repo = AppFixtures.ReviewApproved();
        using var vm = new Harness().Create();
        var moments = 0;
        vm.ProofMoment += () => moments++;
        vm.IsShown = true;
        await vm.OpenAsync(repo.Root, T04);
        await vm.ReloadAsync();
        Assert.Equal(0, moments);

        Integrate(repo, "T04");
        await vm.ReloadAsync();
        Assert.Equal(1, moments);
        Assert.Equal(ReviewText.ProvenDelivered, vm.Page!.ProofBadge);

        await vm.ReloadAsync();
        Assert.Equal(1, moments);
    }

    [Fact]
    public async Task ProofMoment_NotWhileThePageIsHidden()
    {
        using var repo = AppFixtures.ReviewApproved();
        using var vm = new Harness().Create();
        var moments = 0;
        vm.ProofMoment += () => moments++;
        await vm.OpenAsync(repo.Root, T04);

        Integrate(repo, "T04");
        await vm.ReloadAsync();

        Assert.Equal(0, moments);
    }

    [Fact]
    public async Task OpenInEditor_OnlyWhenTheFolderHoldsTheVersion_AndCopyCommitCopiesItsSha()
    {
        using var repo = AppFixtures.Review();
        var h = new Harness();
        using var vm = h.Create();
        Assert.False(vm.OpenInEditorCommand.CanExecute(null)); // no file yet
        await vm.OpenAsync(repo.Root, T03);

        Assert.True(vm.OpenInEditorCommand.CanExecute(null));
        await vm.OpenInEditorCommand.ExecuteAsync(null);
        Assert.Equal(ReviewText.NotInFolderYet, vm.EditorNote);
        Assert.Empty(h.Opened);

        var path = vm.Files[0].Path;
        using (var git = new Repository(repo.Root))
            repo.Write(path, ((Blob)git.Lookup<Commit>(vm.Page!.CopyableCommit)[path].Target).GetContentText());
        await vm.OpenInEditorCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, vm.EditorNote);
        Assert.Equal((Path.GetFullPath(repo.PathOf(path)), OpenVerb.Open), h.Opened.Single());

        h.OpenWorks = false;
        await vm.OpenInEditorCommand.ExecuteAsync(null);
        Assert.Equal(ReviewText.CouldNotOpen, vm.EditorNote);

        vm.CopyCommitCommand.Execute(null);
        Assert.Equal(vm.Page!.CopyableCommit, h.Clipboard.Texts.Single());
        Assert.Equal(40, h.Clipboard.Texts[0].Length);
    }

    [Fact]
    public async Task UnreadableTask_IsThePageError_WithItsCodeBehindDetails()
    {
        using var repo = AppFixtures.Review();
        repo.Write(".kodemancer/state/012.json", "{ broken");
        using var vm = new Harness().Create();

        await vm.OpenAsync(repo.Root, T03);

        Assert.Equal(("review:failed", ReviewCodes.TaskUnreadable), (vm.SceneWord, vm.Problem?.Code));
    }

    [Fact]
    public async Task Loading_ShowsTheSkeletonOnlyAfterItsDelay()
    {
        using var repo = AppFixtures.Review();
        var h = new Harness();
        var gate = new TaskCompletionSource();
        // A slow read: the catalog call (made first, off the UI thread) waits on the gate.
        using var slow = new ReviewViewModel(new ReviewDeps(new InlineDispatcher(), h.Clipboard, NoFileOpener.Instance, h.Time,
            _ =>
            {
                gate.Task.Wait();
                return null;
            }, () => { }));

        var open = slow.OpenAsync(repo.Root, T03);
        Assert.Equal(("review:loading", false), (slow.SceneWord, slow.ShowSkeleton));
        h.Time.Advance(TimeSpan.FromMilliseconds(300));
        Assert.True(slow.ShowSkeleton);
        gate.SetResult();
        await open;
        Assert.False(slow.ShowSkeleton);
    }

    [Fact]
    public async Task OpenAsync_AnotherTask_StartsOnItsFirstFile()
    {
        using var repo = AppFixtures.ReviewApproved();
        using var vm = new Harness().Create();
        await vm.OpenAsync(repo.Root, T03);
        vm.SelectFileCommand.Execute(2);
        Assert.Equal(2, vm.SelectedFile);

        var open = vm.OpenAsync(repo.Root, T04);
        Assert.Equal(0, vm.SelectedFile); // reset by Show, before the new diff (one file) could clamp it
        await open;
        Assert.True(vm.Files[0].Selected);

        await vm.OpenAsync(repo.Root, T03);
        vm.SelectFileCommand.Execute(2);
        vm.Follow(null, null); // the project closed
        Assert.Equal(0, vm.SelectedFile);
    }

    /// <summary>Puts the task's reviewed work on the feature's branch as the engine does (its integration commit).</summary>
    private static void Integrate(FixtureRepo repo, string task)
    {
        using var git = new Repository(repo.Root);
        var branch = git.Branches["kodemancer/012"];
        var work = git.Branches["kodemancer-task/012/" + task].Tip;
        var who = new Signature("Kodemancer", "kodemancer@localhost", DateTimeOffset.UnixEpoch);
        var commit = git.ObjectDatabase.CreateCommit(who, who, $"feat(012): {task} - Add an Export button\n", work.Tree, [branch.Tip], false);
        git.Refs.UpdateTarget(branch.Reference, commit.Id, "test");
    }

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }
}

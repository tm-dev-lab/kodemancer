using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Hosting;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-34 review F-01: a panel drawn for one scope request never grants another. The answer goes through Hosting's real
/// <c>unblock</c> (a sandboxed host), as the app's does.
/// </summary>
public sealed class ScopePanelStaleTests : IDisposable
{
    private readonly string _local = Directory.CreateTempSubdirectory("km-scope-stale-").FullName;

    public void Dispose() => Directory.Delete(_local, recursive: true);

    private HostContext Host => new() { GetEnv = _ => null, LocalDataRoot = _local };

    private DeliveryError? Answer(string root, string spec, string task, string option, string? note, IReadOnlyList<string>? shown)
    {
        var done = DeliveryService.Unblock(Host, root, new DeliverySettings(spec), task, option, note, shown);
        return done.IsSuccess ? null : new DeliveryError(done.Error.Code, done.Error.Message);
    }

    private static WaitItem Item(Testing.Repos.FixtureRepo repo) =>
        Assert.Single(NeedsYouList.Build(AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)), []));

    /// <summary>What a run does when the executor asks again: T03 parks on a new scope request.</summary>
    private static void AskAgain(string root, DateTimeOffset at, params string[] paths)
    {
        var store = new StateStore(new DeliveryPaths(root));
        var snap = store.Load("012").Value;
        var tasks = snap.State!.Tasks.Select(t => t.TaskId != "T03" ? t : t with
        {
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.InProgress,
            NeedsYou = [.. t.NeedsYou, new NeedsYouRecord(NeedsYouKind.NeedsScope, "needs_scope: " + string.Join(", ", paths) + ": more", at)],
            LastResult = t.LastResult! with { NeedsScope = new ScopeRequest(paths, "more") },
        }).ToList();
        Assert.True(store.Save(snap.State with { Tasks = tasks }, snap.Hash).IsSuccess);
    }

    private static TaskState T03(string root) => new StateStore(new DeliveryPaths(root)).Load("012").Value.State!.Tasks.Single(t => t.TaskId == "T03");

    [Fact]
    public async Task StalePanel_AnsweredElsewhereThenANewRequest_RefusedCodedAndNothingGranted()
    {
        using var repo = AppFixtures.NeedsScope();
        var first = Item(repo);
        var panel = new DecisionPanelViewModel(first, repo.Root, Answer, new FakeLauncher());
        Assert.Equal("Allow these 2 files", panel.PrimaryText);

        // Answered elsewhere (the CLI, another window), then the AI asks for other files.
        Assert.Null(Answer(repo.Root, "012", "T03", "continue", null, null));
        AskAgain(repo.Root, new DateTimeOffset(2026, 12, 10, 15, 0, 0, TimeSpan.Zero), ".env.example", "scripts/seed.ts");

        await panel.PrimaryActionCommand.ExecuteAsync(null);

        Assert.Equal(ScopeGrants.RequestChanged, panel.Problem?.Code);
        Assert.Equal(NeedsYouText.RequestChanged, panel.ProblemText);
        Assert.Null(panel.Outcome);
        Assert.Empty(T03(repo.Root).ScopeGrants);
        Assert.Equal(DeliveryTaskStatus.NeedsYou, T03(repo.Root).Status);
        // The new request is a new item: its own panel, its own files and count.
        var second = Item(repo);
        Assert.NotEqual(first.Key, second.Key);
        Assert.Equal([".env.example", "scripts/seed.ts"], new DecisionPanelViewModel(second, repo.Root, Answer, new FakeLauncher()).Grantable);
    }

    [Fact]
    public async Task FreshPanel_AllowTheseFiles_GrantsWhatItShowed()
    {
        using var repo = AppFixtures.NeedsScope();
        var panel = new DecisionPanelViewModel(Item(repo), repo.Root, Answer, new FakeLauncher());

        await panel.PrimaryActionCommand.ExecuteAsync(null);

        Assert.Equal(NeedsYouText.AllowedForTask, panel.Outcome);
        Assert.Equal(["docs/api.md", "CHANGELOG.md"], ScopeGrants.Granted(T03(repo.Root)));
    }

    [Fact]
    public void ReviewFacts_Granted_PrefersTheReceiptOverTheState()
    {
        var state = new TaskState { TaskId = "T03", ScopeGrants = [new ScopeGrant(["docs/state.md"], DateTimeOffset.UnixEpoch)] };
        var receipt = new Receipt
        {
            SpecId = "012", TaskId = "T03", Title = "t", Criteria = [], Proof = [], ProofRuns = [], TestedSha = "a", EvidenceReusedAtIntegration = true,
            Review = new ReviewRecord("m", ReviewVerdict.Approved, "a"), StartedAt = DateTimeOffset.UnixEpoch, CompletedAt = DateTimeOffset.UnixEpoch,
            AllowedByPerson = ["docs/receipt.md"],
        };
        ReviewFacts Facts(Receipt? r) => new("012", "f", "T03", "t", 1, 1, ReviewStage.Delivered, state, "c", r, [], [], null, [], null, "c");

        Assert.Equal(["docs/receipt.md"], Facts(receipt).Granted);
        Assert.Equal(["docs/state.md"], Facts(receipt with { AllowedByPerson = [] }).Granted); // a receipt made before M3-34
        Assert.Equal(["docs/state.md"], Facts(null).Granted);
    }
}

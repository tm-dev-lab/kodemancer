using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Hosting;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-14's question seam end to end: <see cref="HostedPlanner"/> over Hosting's PlanService and the M2-16 planner, with the
/// fake model backend (never a real provider, never the user's config or keys): an answer's note and a change to the plan
/// reach the planner's opening message and are kept in its state.
/// </summary>
public sealed class HostedPlannerTests : IDisposable
{
    private const string Config =
        """
        {
          "connections": [ { "id": "claude", "protocol": "anthropic" } ],
          "tiers": { "deep": { "connection": "claude", "model": "claude-sonnet-4-5" } }
        }
        """;

    private readonly string _home = Directory.CreateTempSubdirectory("km-planner-").FullName;

    public void Dispose() => TempTree.Delete(_home);

    private Func<Core.Catalog.ModelCatalog>? _catalog;

    private (HostedPlanner Planner, FakeModelBackend Backend) Planner(params ScriptedTurn[] turns)
    {
        var backend = new FakeModelBackend(turns);
        var keys = new MemoryKeys();
        keys.Write("Kodemancer/claude", "sk-" + "ant-" + Guid.NewGuid().ToString("N")[..16]); // built at runtime, never a real key
        var host = new HostContext
        {
            GetEnv = name => name == "HOME" ? _home : null,
            IsWindows = false,
            Credentials = keys,
            BackendOverride = _ => backend,
            CatalogFolder = Path.Combine(_home, "catalog"),
            LocalDataRoot = Path.Combine(_home, "data"),
            CurrentDirectory = _home,
        };
        var config = Path.Combine(_home, "config.json");
        File.WriteAllText(config, Config);
        return (new HostedPlanner(host, config, _catalog), backend);
    }

    [Fact]
    public async Task Answers_WithANote_ReachThePlannerAndAreKept()
    {
        using var repo = AppFixtures.Base();
        var (planner, backend) = Planner(ScriptedTurn.FromText("Noted."));

        await planner.RunAsync(new PlanCall(repo.Root, "013") { Answers = [new PlanAnswer("Q1", "b"), new PlanAnswer("Q2", "a", "Euro accounts first.")] },
            CancellationToken.None);

        Assert.True(backend.TurnsPlayed >= 1);
        Assert.Contains("note: Euro accounts first.", string.Join("\n", backend.Requests[0].Messages.Select(m => m.Text)), StringComparison.Ordinal);
        var state = new PlannerStore(new DeliveryPaths(repo.Root), "013").Load().Value!;
        Assert.Equal("Euro accounts first.", state.Answers.Single(a => a.QuestionId == "Q2").Note);
    }

    [Fact]
    public async Task Change_OnACheckedPlan_ReachesThePlannerAndIsKept()
    {
        using var repo = AppFixtures.Planning();
        var (planner, backend) = Planner(ScriptedTurn.FromText("Looking at it."));

        await planner.RunAsync(new PlanCall(repo.Root, "015") { Change = "Make the email its own feature." }, CancellationToken.None);

        Assert.True(backend.TurnsPlayed >= 1);
        Assert.Contains("- Make the email its own feature.", string.Join("\n", backend.Requests[0].Messages.Select(m => m.Text)), StringComparison.Ordinal);
        Assert.Equal(["Make the email its own feature."], new PlannerStore(new DeliveryPaths(repo.Root), "015").Load().Value!.Changes);
    }

    /// <summary>M3-28 (M3-27): the planner prices its calls with the app's live catalog, the one the runs read.</summary>
    [Fact]
    public async Task RunAsync_ReadsTheCatalogItIsGiven_M3_27()
    {
        using var repo = AppFixtures.Planning();
        var reads = 0;
        _catalog = () =>
        {
            Interlocked.Increment(ref reads);
            return Core.Catalog.ModelCatalog.Empty;
        };
        var (planner, backend) = Planner(ScriptedTurn.FromText("Looking at it."));

        await planner.RunAsync(new PlanCall(repo.Root, "015") { Change = "Make the email its own feature." }, CancellationToken.None);

        Assert.True(backend.TurnsPlayed >= 1);
        Assert.True(reads >= 1, "the planner did not read the catalog it was given");
    }

    [Fact]
    public async Task Change_WhileQuestionsWait_IsRefusedWithoutAModelCall()
    {
        using var repo = AppFixtures.Base();
        var (planner, backend) = Planner();

        var r = await planner.RunAsync(new PlanCall(repo.Root, "013") { Change = "Something else." }, CancellationToken.None);

        Assert.Equal(PlannerCodes.ChangeNotNow, r.Code);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task Approve_PlanWithErrors_IsRefusedWithACode()
    {
        using var repo = AppFixtures.PlanningProblems();
        var (planner, _) = Planner();

        var outcome = await planner.ApproveAsync(repo.Root, "015");

        Assert.NotNull(outcome.Error);
        Assert.False(File.Exists(Path.Combine(repo.Root, ".kodemancer", "state", "015.json")));
    }

    /// <summary>
    /// F-03: an exception nobody expected (here the environment itself throws) is a coded result, secrets redacted.
    /// Approval reads no seam a test can make throw; its catch-all is the same two lines.
    /// </summary>
    [Fact]
    public async Task UnexpectedException_IsAnInternalErrorResultWithTheSecretRedacted()
    {
        using var repo = AppFixtures.Planning();
        var secret = "sk-" + "test" + Guid.NewGuid().ToString("N")[..16];
        var host = new HostContext
        {
            GetEnv = _ => throw new InvalidOperationException("environment broke near " + secret),
            IsWindows = false,
            Credentials = new MemoryKeys(),
            CatalogFolder = Path.Combine(_home, "catalog"),
            LocalDataRoot = Path.Combine(_home, "data"),
            CurrentDirectory = _home,
        };
        var planner = new HostedPlanner(host);

        var ran = await planner.RunAsync(new PlanCall(repo.Root, "015") { Change = "Split the PDF task." }, CancellationToken.None);

        Assert.Equal((PlannerEnd.Failed, PlannerCallCodes.InternalError), (ran.End, ran.Code));
        Assert.StartsWith("InvalidOperationException: environment broke near ", ran.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, ran.Detail, StringComparison.Ordinal);
    }

    private sealed class MemoryKeys : ICredentialStore
    {
        private readonly Dictionary<string, string> _items = new(StringComparer.OrdinalIgnoreCase);

        public string? Read(string target) => _items.GetValueOrDefault(target);

        public void Write(string target, string secret) => _items[target] = secret;

        public bool Delete(string target) => _items.Remove(target);
    }
}

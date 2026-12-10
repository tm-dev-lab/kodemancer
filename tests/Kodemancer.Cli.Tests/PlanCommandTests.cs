using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Testing.Fakes;
using LibGit2Sharp;

namespace Kodemancer.Cli.Tests;

/// <summary>M3-25: <c>plan</c> on an empty repository and with a new request while questions are pending; fake model only.</summary>
public sealed class PlanCommandTests : IDisposable
{
    private const string Config =
        """
        {
          "connections": [ { "id": "claude", "protocol": "anthropic" } ],
          "tiers": { "deep": { "connection": "claude", "model": "claude-sonnet-4-5" } }
        }
        """;

    private readonly CliSandbox _box = new();

    public PlanCommandTests()
    {
        _box.WriteConfig(Config);
        _box.SetKey("claude", CliSandbox.FakeKey);
        Repository.Init(_box.Repo);
    }

    public void Dispose() => _box.Dispose();

    private void Seed()
    {
        using var repo = new Repository(_box.Repo);
        File.WriteAllText(Path.Combine(_box.Repo, "a.txt"), "a\n");
        Commands.Stage(repo, "a.txt");
        var sig = new Signature("T", "t@example.invalid", DateTimeOffset.UnixEpoch);
        repo.Commit("seed", sig, sig);
    }

    private static ScriptedTurn Ask() => ScriptedTurn.FromToolCalls([new FakeToolCall(null, "ask_questions", JsonSerializer.Serialize(new
    {
        questions = new[]
        {
            new { id = "Q1", text = "Where is data kept?", options = new[] { new { id = "a", text = "Disk" }, new { id = "b", text = "Memory" } }, recommended = "a", why = "Simplest." },
        },
    }))]);

    private Task<int> Plan(FakeModelBackend backend, params string[] args) =>
        CliApp.RunAsync(["plan", "S1", .. args, "--repo", _box.Repo], _box.Host(backend: () => backend), CancellationToken.None);

    [Fact]
    public async Task Plan_RepositoryWithoutCommits_SaysSoWithACodeAndCallsNoModel_M325()
    {
        var backend = new FakeModelBackend([]);

        var code = await Plan(backend, "Add export.");

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains($"error: {PlanService.NoCommits}: This repository has no commits yet. Commit your code first, then plan.", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task Plan_NewRequestWhileQuestionsPending_SaysSoAndOffersRestart_M325()
    {
        Seed();
        Assert.Equal(ExitCodes.NeedsYou, await Plan(new FakeModelBackend([Ask(), ScriptedTurn.FromText("Asked.")]), "Add export."));
        var idle = new FakeModelBackend([]);

        var code = await Plan(idle, "Something else.");

        var err = _box.Err.ToString();
        Assert.Equal(ExitCodes.NeedsYou, code);
        Assert.Equal(0, idle.TurnsPlayed);
        Assert.Contains($"{PlannerCodes.PendingQuestions}: S1 has 1 pending question(s) from an earlier request. Your new request was not used.", err, StringComparison.Ordinal);
        Assert.Contains("--restart \"<request>\"", err, StringComparison.Ordinal);
        Assert.Contains("(discards the draft, including your edits)", err, StringComparison.Ordinal);
        Assert.Contains("--answer <question>=<option>", _box.Out.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Plan_RestartWhileQuestionsPending_AsksAgainForTheNewRequest_M325()
    {
        Seed();
        Assert.Equal(ExitCodes.NeedsYou, await Plan(new FakeModelBackend([Ask(), ScriptedTurn.FromText("Asked.")]), "Add export."));
        var fresh = new FakeModelBackend([Ask(), ScriptedTurn.FromText("Asked.")]);

        var code = await Plan(fresh, "Something else.", "--restart");

        Assert.Equal(ExitCodes.NeedsYou, code);
        Assert.True(fresh.TurnsPlayed >= 1);
        Assert.Contains("Something else.", fresh.Requests[0].Messages[1].Text, StringComparison.Ordinal);
    }

    private void Approved()
    {
        Assert.True(new StateStore(new DeliveryPaths(_box.Repo)).Save(new SpecState { SpecId = "S1", Status = SpecStatus.InProgress }, null).IsSuccess);
    }

    [Theory]
    [InlineData("--restart", PlannerCodes.RestartApproved)]
    [InlineData(null, PlannerCodes.SpecInDelivery)]
    public async Task Plan_ApprovedSpec_RefusedWithUsageExitAndItsCode_M325F01(string? flag, string expected)
    {
        Seed();
        Approved();
        var idle = new FakeModelBackend([]);

        var code = await (flag is null ? Plan(idle, "Something else.") : Plan(idle, "Something else.", flag));

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains($"plan stopped: {expected}: ", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, idle.TurnsPlayed);
    }

    [Theory]
    [InlineData(PlannerCodes.RestartNeedsRequest, "--restart")]
    [InlineData(PlannerCodes.RestartWithAnswer, "Something else.", "--restart", "--answer", "Q1=a")]
    [InlineData(PlannerCodes.RestartWithAnswer, "Something else.", "--restart", "--decide")]
    public async Task Plan_RestartMisuse_RefusedWithUsageExitAndKeepsStateAndDraft_M325F02(string expected, params string[] args)
    {
        Seed();
        Assert.Equal(ExitCodes.NeedsYou, await Plan(new FakeModelBackend([Ask(), ScriptedTurn.FromText("Asked.")]), "Add export."));
        var paths = new DeliveryPaths(_box.Repo);
        var state = File.ReadAllText(paths.PlannerFile("S1"));
        Directory.CreateDirectory(paths.SpecDir("S1"));
        var draft = Path.Combine(paths.SpecDir("S1"), "spec.md");
        File.WriteAllText(draft, "my edit");
        var idle = new FakeModelBackend([]);

        var code = await Plan(idle, args);

        Assert.Equal(ExitCodes.Usage, code);
        Assert.Contains($"plan stopped: {expected}: ", _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, idle.TurnsPlayed);
        Assert.Equal(state, File.ReadAllText(paths.PlannerFile("S1")));
        Assert.Equal("my edit", File.ReadAllText(draft));
    }

    [Fact]
    public void FailedExit_KeepsFiveForTheModelAndOneForIo_M325F01()
    {
        Assert.Equal(ExitCodes.Internal, PlanCommand.FailedExit(DeliveryCodes.IoError));
        Assert.Equal(ExitCodes.ProviderFailed, PlanCommand.FailedExit(PlannerCodes.PlannerStopped));
    }
}

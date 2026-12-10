using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;
using LibGit2Sharp;

namespace Kodemancer.Hosting.Tests.Delivery;

/// <summary>M3-02: <c>approve</c> as a service over a real seeded repository (DLV-005); results only, no console.</summary>
public sealed class ApprovalServiceTests : IDisposable
{
    private const string Spec = """
        ---
        id: S1
        title: A spec
        status: DRAFT
        ---

        ## Context
        Context.

        ## Approach
        Approach.

        ## Assumptions
        - none

        ## Global Acceptance Criteria
        1. It works.
        """;

    private const string Task = """
        ---
        id: T1
        title: Task T1
        depends_on: []
        scope:
          - src/**
        tier: normal
        skills: []
        proof:
          - tool check
        covers: [G1]
        ---

        ## Objective
        Do it.

        ## Acceptance Criteria
        1. It is done.
        """;

    private readonly HostingSandbox _box = new();

    public ApprovalServiceTests()
    {
        Repository.Init(_box.Repo);
        using var repo = new Repository(_box.Repo);
        File.WriteAllText(Path.Combine(_box.Repo, "a.txt"), "a\n");
        Commands.Stage(repo, "a.txt");
        var sig = new Signature("T", "t@example.invalid", DateTimeOffset.UnixEpoch);
        repo.Commit("seed", sig, sig);
        Directory.CreateDirectory(Paths.TasksDir("S1"));
        File.WriteAllText(Paths.SpecFile("S1"), Spec.ReplaceLineEndings("\n"));
        File.WriteAllText(Paths.TaskFile("S1", "T1"), Task.ReplaceLineEndings("\n"));
    }

    private DeliveryPaths Paths => new(_box.Repo);

    public void Dispose() => _box.Dispose();

    [Fact]
    public void Approve_ValidPlan_CommitsAndSavesTheState()
    {
        var result = ApprovalService.Approve(_box.Context(), _box.Repo, "S1");

        Assert.Null(result.Error);
        Assert.Equal(1, result.TaskCount);
        Assert.False(result.Committed!.AlreadyApproved);
        Assert.Equal("S1", new StateStore(Paths).Load("S1").Value.State!.SpecId);
    }

    [Fact]
    public void Approve_PlanWithErrors_ReturnsTheErrorAndCommitsNothing()
    {
        File.WriteAllText(Paths.TaskFile("S1", "T2"), "not a task file");

        var result = ApprovalService.Approve(_box.Context(), _box.Repo, "S1");

        Assert.StartsWith("the plan has errors: ", result.Error!.Message, StringComparison.Ordinal);
        Assert.Null(result.Committed);
        Assert.Null(new StateStore(Paths).Load("S1").Value.State);
    }
}

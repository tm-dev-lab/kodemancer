using Kodemancer.Core.Git;
using LibGit2Sharp;

namespace Kodemancer.Core.Tests.Git;

public sealed class GitHistoryTests : IDisposable
{
    private const string Main = "refs/heads/main";
    private readonly GitFixture _fx = new();
    private readonly Repository _repo;
    private Commit? _tip;

    public GitHistoryTests()
    {
        _repo = _fx.Init();
    }

    public void Dispose()
    {
        _repo.Dispose();
        _fx.Dispose();
    }

    private Commit Add(string message)
    {
        _tip = GitFixture.Commit(_repo, new Dictionary<string, string> { ["n.txt"] = message }, message, _tip is null ? [] : [_tip]);
        return _tip;
    }

    private static string RevertMessage(Commit c) => $"Revert \"{c.MessageShort}\"\n\nThis reverts commit {c.Sha}.\n";

    private string? Find(string spec, string task)
    {
        using var repo = GitRepository.Open(Path.Combine(_fx.Root, "repo")).Value;
        var r = GitHistory.FindIntegrationCommit(repo, Main, spec, task);
        Assert.True(r.IsSuccess, r.ToString());
        return r.Value;
    }

    [Fact]
    public void Find_ExactPrefix_T1DoesNotMatchT10_DLV002()
    {
        Add("init");
        var t10 = Add("feat(M2): T10 - Ten\n");

        Assert.Null(Find("M2", "T1"));
        Assert.Equal(t10.Sha, Find("M2", "T10"));
        Assert.Null(Find("M", "T10"));
    }

    [Fact]
    public void Find_PrefixWithoutTrailingDash_DoesNotMatch_DLV002()
    {
        Add("feat(M2): T1 Title without the separator\n");
        Add("chore: mentions feat(M2): T1 - inside\n");
        Assert.Null(Find("M2", "T1"));
    }

    [Fact]
    public void Find_RevertedCommit_IsExcluded_DLV002()
    {
        Add("init");
        var t1 = Add("feat(M2): T1 - One\n");
        Add(RevertMessage(t1));

        Assert.Null(Find("M2", "T1"));
    }

    [Fact]
    public void Find_RevertOfTheRevert_CountsAgain_DLV002()
    {
        var t1 = Add("feat(M2): T1 - One\n");
        var revert = Add(RevertMessage(t1));
        Add(RevertMessage(revert));

        Assert.Equal(t1.Sha, Find("M2", "T1"));
    }

    [Fact]
    public void Find_ReintegratedAfterRevert_FindsTheNewCommit_DLV001()
    {
        var first = Add("feat(M2): T1 - One\n");
        Add(RevertMessage(first));
        var second = Add("feat(M2): T1 - One\n\nagain\n");

        Assert.Equal(second.Sha, Find("M2", "T1"));
    }

    [Fact]
    public void Find_BeyondFiveHundredLaterCommits_NoDepthLimit_DLV002()
    {
        var t1 = Add("feat(M2): T1 - One\n");
        for (var i = 0; i < 600; i++)
            Add($"chore: {i}\n");

        Assert.Equal(t1.Sha, Find("M2", "T1"));
    }

    [Fact]
    public void Find_OnlyOnOtherBranch_IsNotIntegrated_DLV001()
    {
        var init = Add("init");
        GitFixture.Commit(_repo, new Dictionary<string, string> { ["x"] = "x" }, "feat(M2): T1 - One\n", [init], "refs/heads/other");

        Assert.Null(Find("M2", "T1"));
    }

    [Theory]
    [InlineData("refs/heads/main", "-M2", "T1")]
    [InlineData("refs/heads/main", "M2", "T1/../x")]
    [InlineData("main", "M2", "T1")]
    [InlineData("refs/heads/--upload-pack=x", "M2", "T1")]
    public void Find_InvalidIdsOrRef_RefusedBeforeGit_DLV007(string branch, string spec, string task)
    {
        Add("init");
        using var repo = GitRepository.Open(Path.Combine(_fx.Root, "repo")).Value;
        Assert.Equal(GitCodes.InvalidArgument, GitHistory.FindIntegrationCommit(repo, branch, spec, task).Error.Code);
    }

    [Fact]
    public void Find_MissingBranch_IsNotFound()
    {
        Add("init");
        using var repo = GitRepository.Open(Path.Combine(_fx.Root, "repo")).Value;
        Assert.Equal(GitCodes.NotFound, GitHistory.FindIntegrationCommit(repo, "refs/heads/nope", "M2", "T1").Error.Code);
    }
}

using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Executor;

namespace Kodemancer.Cli.Tests;

/// <summary>M3-34: a scope request answered from the terminal: <c>status</c> offers the grant, <c>unblock</c> saves it.</summary>
public sealed partial class DeliveryCommandsTests
{
    private void AskForScope(params string[] paths) => SetTask(State().Tasks[0] with
    {
        Status = DeliveryTaskStatus.NeedsYou,
        ResumeStatus = DeliveryTaskStatus.InProgress,
        NeedsYou = [new NeedsYouRecord(NeedsYouKind.NeedsScope, "needs_scope: " + string.Join(", ", paths) + ": the guide must change", DateTimeOffset.UnixEpoch)],
        LastResult = new ExecutorResult([], [], [], "s", new ScopeRequest(paths, "the guide must change"), null),
    });

    [Fact]
    public async Task StatusAndUnblock_ScopeRequest_OffersAllowFilesAndSavesTheGrant_M3_34()
    {
        Assert.Equal(0, await Cli("approve", "S1"));
        AskForScope("docs/api.md", ".github/workflows/ci.yml");

        Assert.Equal(0, await Cli("status", "S1"));
        var status = _box.Out.ToString();
        Assert.Contains("--option allow_files: Allow the files the task asked for, for this task only, and continue", status, StringComparison.Ordinal);
        Assert.Contains("cannot be allowed: .github/workflows/ci.yml (grant_protected_path)", status, StringComparison.Ordinal);
        Assert.Contains("allow_files grants: docs/api.md (add --paths docs/api.md to grant only these)", status, StringComparison.Ordinal);

        Assert.Equal(0, await Cli("unblock", "S1", "T1", "--option", "allow_files"));
        var task = State().Tasks[0];
        Assert.Equal(DeliveryTaskStatus.InProgress, task.Status);
        Assert.Equal(["docs/api.md"], ScopeGrants.Granted(task));
        Assert.Contains(".github/workflows/ci.yml", task.Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unblock_AllowFiles_EveryPathProtected_FailsCoded_M3_34()
    {
        Assert.Equal(0, await Cli("approve", "S1"));
        AskForScope(".git/config");

        Assert.Equal(2, await Cli("unblock", "S1", "T1", "--option", "allow_files"));

        Assert.Contains(ScopeGrants.NothingToGrant, _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Empty(State().Tasks[0].ScopeGrants);
    }

    [Fact]
    public async Task Unblock_AllowFilesWithPaths_RequestChangedSinceStatus_RefusedCoded_F01()
    {
        Assert.Equal(0, await Cli("approve", "S1"));
        AskForScope("docs/other.md");

        Assert.Equal(2, await Cli("unblock", "S1", "T1", "--option", "allow_files", "--paths", "docs/api.md"));

        Assert.Contains(ScopeGrants.RequestChanged, _box.Err.ToString(), StringComparison.Ordinal);
        Assert.Empty(State().Tasks[0].ScopeGrants);
        Assert.Equal(0, await Cli("unblock", "S1", "T1", "--option", "allow_files", "--paths", "docs/other.md"));
        Assert.Equal(["docs/other.md"], ScopeGrants.Granted(State().Tasks[0]));
    }
}

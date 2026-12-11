using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git.Worktrees;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>
/// M3-38: the app asks for the person's name and email before the hand-off. With <see cref="RunnerOptions.IdentityMissing"/> and no
/// Git identity, the base branch (<c>trunk</c>) is not moved and the hand-off waits (<c>identity_missing</c>); Check again with the
/// identity saved delivers. Without the option, DLV-084's fallback delivers as before (the CLI).
/// </summary>
public sealed class IdentityHandoffTests : IDisposable
{
    private const string Trunk = "refs/heads/trunk";
    private static readonly GitIdentity NoIdentity = GitIdentity.From(null, null);
    private readonly RunnerFixture _fx = new();
    private readonly string _start;

    public IdentityHandoffTests()
    {
        _fx.Approve("T1");
        _start = GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value!;
        Assert.True(GitRefs.AdvanceFromExpected(_fx.Main, Trunk, GitRefs.Absent, _start, "test", WorktreeFixture.Identity).IsSuccess);
        var loaded = _fx.Store.Load(RunnerFixture.Spec).Value;
        Assert.True(_fx.Store.Save(loaded.State! with { BaseBranch = "trunk", BaseSha = _start }, loaded.Hash).IsSuccess);
    }

    public void Dispose() => _fx.Dispose();

    private static RunnerOptions Ask(GitIdentity identity) => new() { IdentityMissing = () => identity.UsesFallback };

    private string? TrunkTip => GitRefs.Tip(_fx.Main, Trunk).Value;

    private Task<RunReport> Run(RunnerOptions options, GitIdentity identity) =>
        _fx.Runner(options, identity: identity).RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(RunnerFixture.Doc("T1"))], CancellationToken.None);

    [Fact]
    public void From_MissingKey_UsesFallback()
    {
        Assert.True(GitIdentity.From(null, "a@b.c").UsesFallback);
        Assert.True(GitIdentity.From("Ana", " ").UsesFallback);
        Assert.False(GitIdentity.From("Ana", "a@b.c").UsesFallback);
    }

    [Fact]
    public async Task Run_AskForIdentityWithNone_WaitsAndBaseNotMoved()
    {
        var report = await Run(Ask(NoIdentity), NoIdentity);

        Assert.Equal(RunEnd.Completed, report.End);
        var handoff = Assert.IsType<HandoffState>(report.Handoff);
        Assert.Equal(HandoffCodes.IdentityMissing, handoff.Code);
        Assert.True(handoff.IsWaitingForIdentity);
        Assert.False(handoff.IsDelivered);
        Assert.False(handoff.IsHeld);
        Assert.Null(handoff.Command);
        Assert.Equal(_start, TrunkTip);
        Assert.Equal(handoff, _fx.State().Handoff);
    }

    [Fact]
    public async Task HandoffAgain_IdentitySavedAfterTheWait_Delivers()
    {
        await Run(Ask(NoIdentity), NoIdentity);

        var still = _fx.Runner(Ask(NoIdentity), identity: NoIdentity).HandoffAgain(RunnerFixture.Spec);
        Assert.Equal(HandoffCodes.IdentityMissing, still.Value.Code);
        Assert.Equal(_start, TrunkTip);

        var again = _fx.Runner(Ask(GitIdentity.From("Ana Souza", "ana@invoicer.app")), identity: GitIdentity.From("Ana Souza", "ana@invoicer.app")).HandoffAgain(RunnerFixture.Spec);

        Assert.True(again.Value.IsDelivered);
        Assert.Equal(GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value, TrunkTip);
    }

    [Fact]
    public async Task Run_AfterAWait_WithIdentityNow_DecidesAgainAndDelivers()
    {
        await Run(Ask(NoIdentity), NoIdentity);

        var report = await Run(Ask(GitIdentity.From("Ana Souza", "ana@invoicer.app")), GitIdentity.From("Ana Souza", "ana@invoicer.app"));

        Assert.True(report.Handoff!.IsDelivered);
    }

    [Fact]
    public async Task Run_WithoutAskForIdentity_FallbackDelivers_DLV_084()
    {
        var report = await Run(new RunnerOptions(), NoIdentity);

        Assert.True(report.Handoff!.IsDelivered);
        Assert.Equal(GitRefs.Tip(_fx.Main, RunnerFixture.BaseRef).Value, TrunkTip);
    }
}

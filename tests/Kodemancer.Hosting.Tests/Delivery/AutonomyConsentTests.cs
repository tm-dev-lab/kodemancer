using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Hosting.Tests.Delivery;

/// <summary>M3-24 (0) consent and (9) the global Pause, as Hosting services; the run settings they allow (<see cref="DeliveryService.Allowed"/>).</summary>
public sealed class AutonomyConsentTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private readonly HostingSandbox _box = new();

    private DeliveryPaths Paths => new(_box.Repo);

    public void Dispose() => _box.Dispose();

    private static DeliverySettings Autonomous(string spec = "012", decimal? cap = null) => new(spec) { Autonomy = AutonomyMode.Autonomous, MaxUsd = cap };

    [Fact]
    public void Allowed_AutonomousWithoutConsent_RefusedWithCode()
    {
        var allowed = DeliveryService.Allowed(Paths, Autonomous());

        Assert.Equal(AutonomyCodes.ConsentMissing, allowed.Error.Code);
    }

    [Fact]
    public void Allowed_GuidedWithoutConsent_Unchanged()
    {
        var settings = new DeliverySettings("012") { MaxUsd = 3m };

        Assert.Same(settings, DeliveryService.Allowed(Paths, settings).Value);
    }

    [Fact]
    public void Record_ProjectConsent_CoversEveryFeatureAndItsLimitIsTheCap()
    {
        var recorded = AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, 15m));
        Assert.True(recorded.IsSuccess, recorded.ToString());

        var allowed = DeliveryService.Allowed(Paths, Autonomous("013")).Value;

        Assert.Equal(15m, allowed.MaxUsd);
        Assert.Equal(new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, 15m), AutonomyConsents.For(Paths, "013").Value);
        Assert.True(File.Exists(Path.Combine(Paths.StateDir, "project.autonomy.json")));
        Assert.False(DeliveryIds.IsValid("project.autonomy")); // never a spec's state file (M3-08 F-01)
    }

    [Fact]
    public void For_FeatureConsentWinsOverTheProjects()
    {
        AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, 15m));
        AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 4m));

        Assert.Equal(4m, AutonomyConsents.For(Paths, "012").Value!.SpendLimitUsd);
        Assert.Equal(15m, AutonomyConsents.For(Paths, "013").Value!.SpendLimitUsd);
    }

    [Fact]
    public void Allowed_CapBelowTheAcceptedLimit_KeptAboveIt_Refused()
    {
        AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 10m));

        Assert.Equal(6m, DeliveryService.Allowed(Paths, Autonomous(cap: 6m)).Value.MaxUsd);
        Assert.Equal(AutonomyCodes.LimitAboveConsent, DeliveryService.Allowed(Paths, Autonomous(cap: 11m)).Error.Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Record_LimitNotPositive_Refused(int limit)
    {
        var recorded = AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, limit));

        Assert.Equal(AutonomyCodes.LimitInvalid, recorded.Error.Code);
        Assert.Null(AutonomyConsents.For(Paths, "012").Value);
    }

    [Fact]
    public void Record_FeatureScopeWithoutSpec_Refused()
    {
        Assert.Equal(DeliveryCodes.InvalidId, AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, null, "Ana", Now, 5m)).Error.Code);
        Assert.Equal(DeliveryCodes.InvalidId, AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Project, "012", "Ana", Now, 5m)).Error.Code);
    }

    [Fact]
    public void Withdraw_SwitchBackToGuided_AutonomousRefusedAgain()
    {
        AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 5m));

        Assert.Null(AutonomyConsents.Withdraw(Paths, ConsentScope.Feature, "012"));

        Assert.Equal(AutonomyCodes.ConsentMissing, DeliveryService.Allowed(Paths, Autonomous()).Error.Code);
    }

    [Fact]
    public void For_CorruptFile_FailsClosedNeverReadAsConsent()
    {
        Directory.CreateDirectory(Paths.StateDir);
        File.WriteAllText(AutonomyConsents.FilePath(Paths), "not json");

        Assert.False(AutonomyConsents.For(Paths, "012").IsSuccess);
        Assert.Equal(DeliveryCodes.InvalidState, DeliveryService.Allowed(Paths, Autonomous()).Error.Code);
    }

    [Fact]
    public void Accept_RecordsTheRepositorysGitIdentityAndTheDate()
    {
        LibGit2Sharp.Repository.Init(_box.Repo);
        using (var repo = new LibGit2Sharp.Repository(_box.Repo))
        {
            repo.Config.Set("user.name", "Ana Lima");
            repo.Config.Set("user.email", "ana@example.com");
        }

        var accepted = AutonomyConsents.Accept(_box.Repo, ConsentScope.Project, null, 20m, Now);

        Assert.True(accepted.IsSuccess, accepted.ToString());
        Assert.Equal(("Ana Lima", Now, 20m), (accepted.Value.AcceptedBy, accepted.Value.AcceptedAt, accepted.Value.SpendLimitUsd));
    }

    [Fact]
    public void Pause_EveryModeRefusedUntilResumed()
    {
        Assert.False(ProjectPause.IsPaused(Paths));
        Assert.Null(ProjectPause.Pause(Paths, Now));

        Assert.Equal(Now, ProjectPause.PausedAt(Paths));
        Assert.Equal(AutonomyCodes.Paused, DeliveryService.Allowed(Paths, new DeliverySettings("012")).Error.Code);
        Assert.Null(ProjectPause.Pause(Paths, Now.AddHours(1))); // pausing again keeps the first time
        Assert.Equal(Now, ProjectPause.PausedAt(Paths));

        Assert.Null(ProjectPause.Resume(Paths));
        Assert.True(DeliveryService.Allowed(Paths, new DeliverySettings("012")).IsSuccess);
        Assert.Null(ProjectPause.Resume(Paths)); // resuming twice does nothing
    }

    [Fact]
    public void Pause_DamagedFile_StillPaused()
    {
        Directory.CreateDirectory(Paths.StateDir);
        File.WriteAllText(ProjectPause.FilePath(Paths), "{");

        Assert.True(ProjectPause.IsPaused(Paths));
    }
}

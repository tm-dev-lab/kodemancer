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

    [Fact]
    public void FollowConsent_FeatureConsent_RunsAutonomousCappedAtTheConsentsLimit()
    {
        Assert.True(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 15m)).IsSuccess);

        var run = AutonomyConsents.FollowConsent(Paths, new DeliverySettings("012"));
        var other = AutonomyConsents.FollowConsent(Paths, new DeliverySettings("013"));

        Assert.Equal((AutonomyMode.Autonomous, 15m), (run.Autonomy, run.MaxUsd));
        Assert.Null(other.Autonomy); // another feature stays Guided
        Assert.True(DeliveryService.Allowed(Paths, run).IsSuccess); // the engine's own check accepts it
    }

    [Fact]
    public void FollowConsent_Withdrawn_TheNextRunIsGuided()
    {
        Assert.True(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 15m)).IsSuccess);
        Assert.Null(AutonomyConsents.Withdraw(Paths, ConsentScope.Feature, "012"));

        var settings = new DeliverySettings("012") { Autonomy = AutonomyMode.Guided };

        Assert.Same(settings, AutonomyConsents.FollowConsent(Paths, settings));
    }

    [Fact]
    public void FollowConsent_FeatureConsent_ALowerRunCapStaysAndNeverAboveTheLimit()
    {
        Assert.True(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 15m)).IsSuccess);

        var lower = AutonomyConsents.FollowConsent(Paths, new DeliverySettings("012") { MaxUsd = 4m });
        var higher = AutonomyConsents.FollowConsent(Paths, new DeliverySettings("012") { MaxUsd = 40m });

        Assert.Equal((AutonomyMode.Autonomous, 4m), (lower.Autonomy, lower.MaxUsd));
        Assert.Equal((AutonomyMode.Autonomous, 15m), (higher.Autonomy, higher.MaxUsd)); // never above what the user accepted
        Assert.True(DeliveryService.Allowed(Paths, higher).IsSuccess);
    }

    [Fact]
    public void FollowConsent_ProjectConsentAlone_RunsAutonomous_M3_15()
    {
        // M3-15 closes review F-04: the project's yes (Settings) covers every feature, and the lane reads the same one.
        Assert.True(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, null)).IsSuccess);

        var run = AutonomyConsents.FollowConsent(Paths, new DeliverySettings("012"));

        Assert.Equal((AutonomyMode.Autonomous, (decimal?)null), (run.Autonomy, run.MaxUsd));
        Assert.Null(AutonomyConsents.ForFeature(Paths, "012"));
        Assert.Equal(ConsentScope.Project, AutonomyConsents.Covering(Paths, "012")!.Scope);
    }

    [Fact]
    public void ChooseGuided_UnderAProjectConsent_TheFeatureIsGuidedAndTheOthersStayCovered()
    {
        var project = new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, null);
        Assert.True(AutonomyConsents.Record(Paths, project).IsSuccess);

        Assert.Null(AutonomyConsents.ChooseGuided(Paths, "012"));

        Assert.Null(AutonomyConsents.Covering(Paths, "012")); // the lane's switch and the run read Guided
        Assert.Equal(AutonomyMode.Guided, AutonomyConsents.FollowConsent(Paths, new DeliverySettings("012") { Autonomy = AutonomyMode.Guided }).Autonomy);
        Assert.Equal(project, AutonomyConsents.Covering(Paths, "013"));
        Assert.Equal(project, AutonomyConsents.ForProject(Paths));
    }

    [Fact]
    public void Record_FeatureConsentAfterGuided_ReplacesTheGuidedChoice()
    {
        Assert.True(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, null)).IsSuccess);
        Assert.Null(AutonomyConsents.ChooseGuided(Paths, "012"));
        var own = new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 9m);

        Assert.True(AutonomyConsents.Record(Paths, own).IsSuccess);
        Assert.Null(AutonomyConsents.Withdraw(Paths, ConsentScope.Feature, "012"));

        // The Guided mark went with the feature's own yes, so the project's covers it again.
        Assert.Equal(ConsentScope.Project, AutonomyConsents.Covering(Paths, "012")!.Scope);
    }

    [Fact]
    public void ChooseGuided_WithoutAProjectConsent_OnlyRemovesTheFeaturesOwn()
    {
        Assert.True(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 9m)).IsSuccess);

        Assert.Null(AutonomyConsents.ChooseGuided(Paths, "012"));
        Assert.True(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Project, null, "Ana", Now, null)).IsSuccess);

        Assert.Equal(ConsentScope.Project, AutonomyConsents.Covering(Paths, "012")!.Scope); // no mark was left behind
        Assert.DoesNotContain("guided_features", File.ReadAllText(AutonomyConsents.FilePath(Paths)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(15.0, null, 15.0)]
    [InlineData(null, 20.0, 20.0)]
    [InlineData(15.0, 10.0, 10.0)]
    [InlineData(5.0, 10.0, 5.0)]
    public void EffectiveCap_SmallerOfRunCapAndConsentLimit_ReviewF02(double? run, double? limit, double? expected)
    {
        var consent = new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, (decimal?)limit);

        Assert.Equal((decimal?)expected, AutonomyConsents.EffectiveCap((decimal?)run, consent));
        Assert.Equal((decimal?)run, AutonomyConsents.EffectiveCap((decimal?)run, null)); // Guided: the run's cap alone
    }

    [Fact]
    public void Holds_WithdrawnOrUnreadable_False_ReviewF03()
    {
        var consent = new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, null);
        Assert.True(AutonomyConsents.Record(Paths, consent).IsSuccess);
        Assert.True(AutonomyConsents.Holds(Paths, consent));

        Assert.Null(AutonomyConsents.Withdraw(Paths, ConsentScope.Feature, "012"));
        Assert.False(AutonomyConsents.Holds(Paths, consent));

        Assert.True(AutonomyConsents.Record(Paths, consent).IsSuccess);
        File.WriteAllText(AutonomyConsents.FilePath(Paths), "not json");
        Assert.False(AutonomyConsents.Holds(Paths, consent)); // fail closed
    }

    [Fact]
    public void FollowConsent_ExplicitAutonomousOrUnreadableConsent_Unchanged()
    {
        Assert.True(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 15m)).IsSuccess);
        var autonomous = new DeliverySettings("012") { Autonomy = AutonomyMode.Autonomous, MaxUsd = 3m };
        Assert.Same(autonomous, AutonomyConsents.FollowConsent(Paths, autonomous));

        File.WriteAllText(AutonomyConsents.FilePath(Paths), "not json");
        var guided = new DeliverySettings("012");
        Assert.Same(guided, AutonomyConsents.FollowConsent(Paths, guided)); // fail closed: Guided
    }

    [Fact]
    public void FollowConsent_ConsentWithoutALimit_RunsAutonomousWithNoCap()
    {
        // Owner, 2026-12-10: no spending limit by default; a consent without one is no cap (not "stop at once").
        Assert.True(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, null)).IsSuccess);

        var run = AutonomyConsents.FollowConsent(Paths, new DeliverySettings("012"));
        var capped = AutonomyConsents.FollowConsent(Paths, new DeliverySettings("012") { MaxUsd = 7m });

        Assert.Equal((AutonomyMode.Autonomous, (decimal?)null), (run.Autonomy, run.MaxUsd));
        Assert.Equal((decimal?)null, DeliveryService.Allowed(Paths, run).Value.MaxUsd);
        Assert.Equal(7m, DeliveryService.Allowed(Paths, capped).Value.MaxUsd); // the run's explicit cap still applies
        Assert.Equal(40m, DeliveryService.Allowed(Paths, Autonomous(cap: 40m)).Value.MaxUsd); // nothing accepted to exceed
    }

    [Fact]
    public void Record_ZeroLimit_RefusedButNoLimitIsValid()
    {
        Assert.Equal(AutonomyCodes.LimitInvalid,
            AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, 0m)).Error.Code);
        Assert.Null(AutonomyConsents.Record(Paths, new AutonomyConsent(ConsentScope.Feature, "012", "Ana", Now, null)).Value.SpendLimitUsd);
    }

    [Fact]
    public void Holds_AcceptedAgain_FalseUnlessTheSameRecord_ReviewF05()
    {
        var started = new AutonomyConsent(ConsentScope.Feature, "012", "Ana", new DateTimeOffset(2026, 12, 10, 9, 30, 15, 123, TimeSpan.FromHours(-3)), 15.00m);
        Assert.True(AutonomyConsents.Record(Paths, started).IsSuccess);

        // The JSON round trip keeps the time (offset and milliseconds) and the decimal limit equal, so an untouched consent holds.
        Assert.Equal(started, AutonomyConsents.For(Paths, "012").Value);
        Assert.True(AutonomyConsents.Holds(Paths, started));
        Assert.True(AutonomyConsents.Holds(Paths, started with { SpendLimitUsd = 15m })); // 15 and 15.00 are one limit

        Assert.True(AutonomyConsents.Record(Paths, started with { SpendLimitUsd = 30m }).IsSuccess);
        Assert.False(AutonomyConsents.Holds(Paths, started)); // another limit

        Assert.True(AutonomyConsents.Record(Paths, started with { SpendLimitUsd = null }).IsSuccess);
        Assert.False(AutonomyConsents.Holds(Paths, started)); // no limit now

        Assert.True(AutonomyConsents.Record(Paths, started with { AcceptedAt = started.AcceptedAt.AddMinutes(1) }).IsSuccess);
        Assert.False(AutonomyConsents.Holds(Paths, started)); // the same limit, accepted again later
    }
}

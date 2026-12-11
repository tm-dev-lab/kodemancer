using Kodemancer.Presentation.Shell;

namespace Kodemancer.Presentation.Tests.Shell;

public sealed class MotionCatalogTests
{
    [Fact]
    public void For_PageNavigation_IsAppearWith180msAnd6pxRise()
    {
        var spec = MotionCatalog.For(MotionMoment.PageNavigation, reduced: false);

        Assert.Equal((MotionKind.FadeRise, 180.0, 6.0, MotionEasing.Decelerate), (spec.Kind, spec.Duration.TotalMilliseconds, spec.RisePx, spec.Easing));
    }

    [Fact]
    public void For_TitleBarChip_IsCrossFade() =>
        Assert.Equal(MotionKind.CrossFade, MotionCatalog.For(MotionMoment.TitleBarChip, reduced: false).Kind);

    [Fact]
    public void For_LoadingToContent_WaitsForTheSkeletonDelay() =>
        Assert.Equal(MotionCatalog.SkeletonDelay, MotionCatalog.For(MotionMoment.LoadingToContent, reduced: false).Delay);

    [Fact]
    public void For_Reduced_NothingMovesEveryMomentIsShort()
    {
        foreach (var moment in MotionCatalog.All)
        {
            var spec = MotionCatalog.For(moment, reduced: true);

            Assert.Equal(0, spec.RisePx);
            Assert.NotEqual(MotionKind.FadeRise, spec.Kind);
            Assert.NotEqual(MotionKind.Slide, spec.Kind);
            Assert.NotEqual(MotionKind.Reveal, spec.Kind); // M3-10: no clip reveal under reduced motion either
            Assert.True(spec.Duration <= MotionCatalog.ReducedCrossFade, moment.ToString());
            Assert.Equal(TimeSpan.Zero, spec.Delay);
        }
    }

    [Fact]
    public void For_EveryMoment_HasASpecInBothModes()
    {
        foreach (var moment in MotionCatalog.All)
        {
            Assert.True(MotionCatalog.For(moment, reduced: false).Duration > TimeSpan.Zero, moment.ToString());
            _ = MotionCatalog.For(moment, reduced: true);
        }
    }

    [Theory]
    [InlineData(MotionMoment.CardChangesColumn, MotionKind.Slide, 240.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.CardReachesDelivered, MotionKind.CrossFade, 240.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.ProgressAndSpend, MotionKind.CrossFade, 120.0, MotionEasing.Linear)]
    [InlineData(MotionMoment.DialogEnters, MotionKind.FadeRise, 180.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.DialogLeaves, MotionKind.CrossFade, 120.0, MotionEasing.Accelerate)]
    [InlineData(MotionMoment.SettingSaved, MotionKind.CrossFade, 240.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.KeyStateChanges, MotionKind.CrossFade, 120.0, MotionEasing.Linear)]
    [InlineData(MotionMoment.SettingsAppear, MotionKind.FadeRise, 180.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.NeedsYouAppears, MotionKind.Reveal, 180.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.NeedsYouResolves, MotionKind.CrossFade, 240.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.NeedsYouLeaves, MotionKind.CrossFade, 120.0, MotionEasing.Accelerate)]
    [InlineData(MotionMoment.NeedsYouCount, MotionKind.CrossFade, 120.0, MotionEasing.Linear)]
    [InlineData(MotionMoment.ReviewOpensFromCard, MotionKind.Slide, 240.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.ProofMoment, MotionKind.Slide, 320.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.AttemptResolves, MotionKind.CrossFade, 240.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.DiffViewSwitch, MotionKind.CrossFade, 120.0, MotionEasing.Linear)]
    [InlineData(MotionMoment.ReviewAppear, MotionKind.FadeRise, 180.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.RerunResolves, MotionKind.CrossFade, 240.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.FinishAppear, MotionKind.FadeRise, 180.0, MotionEasing.Decelerate)]
    [InlineData(MotionMoment.DeliveryProof, MotionKind.Slide, 320.0, MotionEasing.Decelerate)]
    public void For_BoardMoments_FollowStoryboardS10(MotionMoment moment, MotionKind kind, double ms, MotionEasing easing)
    {
        var spec = MotionCatalog.For(moment, reduced: false);

        Assert.Equal((kind, ms, easing), (spec.Kind, spec.Duration.TotalMilliseconds, spec.Easing));
    }

    [Fact]
    public void For_CardChangesColumnReduced_IsAShortCrossFadeInPlace()
    {
        var spec = MotionCatalog.For(MotionMoment.CardChangesColumn, reduced: true);

        Assert.Equal((MotionKind.CrossFade, 100.0), (spec.Kind, spec.Duration.TotalMilliseconds));
    }

    [Fact]
    public void ConfirmStagger_Is40ms() => Assert.Equal(40.0, MotionCatalog.ConfirmStagger.TotalMilliseconds);

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public void IsReduced_SystemOffOrSwitchOn_IsReduced(bool system, bool user, bool expected) =>
        Assert.Equal(expected, MotionCatalog.IsReduced(system, user));

    [Fact]
    public void Bezier_Decelerate_IsFluentDecelerate() =>
        Assert.Equal((0.1f, 0.9f, 0.2f, 1.0f), MotionCatalog.For(MotionMoment.PageNavigation, reduced: false).Bezier);
}

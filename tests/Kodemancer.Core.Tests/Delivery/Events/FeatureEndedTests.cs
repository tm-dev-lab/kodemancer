using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Events;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery.Events;

/// <summary>M3-22h: the feature's ending, from the durable state before and after one write (gap5/DeliveredBanner, DeliveredToasts).</summary>
public sealed class FeatureEndedTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    private static SpecState State(HandoffState? handoff = null, FinalVerificationState? final = null) =>
        new() { SpecId = "014", Status = SpecStatus.InProgress, Handoff = handoff, Final = final };

    private static HandoffState Handoff(string code, int minute = 0) => new(code, "detail", null, At.AddMinutes(minute));

    private static FinalVerificationState Final(FinalVerificationStatus status, string? fix = null) =>
        new(status, "d", [], [], At)
        {
            Fix = fix is null ? null : new FinalFixTask(fix, TaskTier.Normal, [], [], [], ["G1: it works"]),
        };

    private static FeatureEnding? Ended(SpecState before, SpecState after) =>
        StateEvents.Diff(before, after).OfType<FeatureEnded>().SingleOrDefault()?.Ending;

    [Theory]
    [InlineData(HandoffCodes.Delivered, FeatureEnding.Delivered)]
    [InlineData(HandoffCodes.AdvancedCheckout, FeatureEnding.Delivered)]
    [InlineData(HandoffCodes.HeldNotProven, FeatureEnding.Held)]
    [InlineData(HandoffCodes.HeldNotChecked, FeatureEnding.Held)]
    [InlineData(HandoffCodes.IdentityMissing, FeatureEnding.WaitsForYou)]
    [InlineData(HandoffCodes.SameFile, FeatureEnding.WaitsForYou)]
    [InlineData(HandoffCodes.BaseMoved, FeatureEnding.WaitsForYou)]
    public void Diff_NewHandoff_RaisesItsEnding(string code, FeatureEnding expected) =>
        Assert.Equal(expected, Ended(State(), State(Handoff(code))));

    [Fact]
    public void Diff_SameHandoffSavedAgain_RaisesNothing() =>
        Assert.Null(Ended(State(Handoff(HandoffCodes.Delivered)), State(Handoff(HandoffCodes.Delivered)) with { Status = SpecStatus.Completed }));

    [Fact]
    public void Diff_WaitThenDelivered_RaisesDelivered() =>
        Assert.Equal(FeatureEnding.Delivered, Ended(State(Handoff(HandoffCodes.IdentityMissing)), State(Handoff(HandoffCodes.Delivered, 1))));

    [Fact]
    public void Diff_FirstSight_RaisesNothing() =>
        Assert.Empty(StateEvents.Diff(null, State(Handoff(HandoffCodes.Delivered))));

    [Fact]
    public void Diff_FixProposed_RaisesFixStarted() =>
        Assert.Equal(FeatureEnding.FixStarted, Ended(State(), State(final: Final(FinalVerificationStatus.FixProposed, "T07"))));

    [Fact]
    public void Diff_FixConfirmedAfterProposed_RaisesNothingNew() =>
        Assert.Null(Ended(State(final: Final(FinalVerificationStatus.FixProposed, "T07")), State(final: Final(FinalVerificationStatus.FixConfirmed, "T07"))));

    [Fact]
    public void Diff_PassedVerdict_IsNoEndingYet() =>
        Assert.Null(Ended(State(), State(final: Final(FinalVerificationStatus.Passed))));
}

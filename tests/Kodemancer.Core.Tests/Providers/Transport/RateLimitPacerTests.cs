using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class RateLimitPacerTests
{
    private static readonly TimeSpan Zero = TimeSpan.Zero;

    private static QuotaSnapshot Limits(long? requests = null, long? tokens = null) =>
        QuotaSnapshot.Empty with { LimitRequests = requests, LimitTokens = tokens };

    private static async Task<PaceTicket> Reserve(RateLimitPacer pacer, FakeTime time, long tokens = 10, List<TransportNotice>? notices = null)
    {
        var reservation = await time.Drive(pacer.ReserveAsync(tokens, notices is null ? null : notices.Add, CancellationToken.None));
        var ticket = Assert.IsType<PaceReservation.Granted>(reservation).Ticket;
        ticket.MarkSent();
        return ticket;
    }

    [Fact]
    public async Task ReserveAsync_WithoutAnySignal_NeverWaits_PRV020()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        for (var i = 0; i < 50; i++)
        {
            Assert.Equal(Zero, (await Reserve(pacer, time, 100_000)).Waited);
        }
    }

    [Fact]
    public async Task ReserveAsync_ConcurrentRequests_KeepArrivalOrderAndNeverExceedTheCeiling_PRV020()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(Limits(requests: 2));
        var pending = Enumerable.Range(0, 5).Select(_ => pacer.ReserveAsync(1, null, CancellationToken.None)).ToArray();
        var waits = new List<TimeSpan>();
        foreach (var task in pending)
        {
            waits.Add(((PaceReservation.Granted)await time.Drive(task)).Ticket.Waited);
        }
        // 2 per 60 s window: the ceiling wins over the wait cap (M1-02 F-01).
        Assert.Equal([Zero, Zero, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120)], waits);
        foreach (var slot in waits)
        {
            Assert.True(waits.Count(other => other > slot - TimeSpan.FromSeconds(60) && other <= slot) <= 2,
                $"more than 2 requests in the 60 s window ending at {slot}");
        }
    }

    [Fact]
    public async Task ReserveAsync_QueueBeyondTheWaitCap_RefreshesTheWaitNotice_PRV018_PRV020()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(Limits(requests: 1));
        await Reserve(pacer, time);
        var second = pacer.ReserveAsync(1, null, CancellationToken.None); // queued for 60 s
        var notices = new List<TransportNotice>();
        var third = (PaceReservation.Granted)await time.Drive(pacer.ReserveAsync(1, notices.Add, CancellationToken.None));
        Assert.Equal(TimeSpan.FromSeconds(120), third.Ticket.Waited);
        Assert.Equal([120, 105, 90, 75, 60, 45, 30, 15], notices.Cast<TransportNotice.PaceWait>().Select(n => n.Seconds));
        Assert.IsType<PaceReservation.Granted>(await second);
    }

    [Fact]
    public async Task ReserveAsync_HostileHeaderReset_IsCappedAt60Seconds_PRV021()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(QuotaSnapshot.Empty with { RemainingRequests = 0, RequestsResetAt = time.GetUtcNow().AddDays(1) });
        Assert.Equal(TimeSpan.FromSeconds(60), (await Reserve(pacer, time)).Waited);
    }

    [Fact]
    public async Task ReserveAsync_TicketDroppedBeforeSending_GivesTheSlotBack_PRV020()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(Limits(requests: 2));
        await Reserve(pacer, time);
        var unsent = ((PaceReservation.Granted)await pacer.ReserveAsync(1, null, CancellationToken.None)).Ticket;
        unsent.Dispose(); // never sent
        Assert.Equal(Zero, (await Reserve(pacer, time)).Waited);
    }

    [Fact]
    public async Task Complete_ActualUsage_CorrectsTheEstimate_PRV020()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(Limits(tokens: 1000));
        var first = await Reserve(pacer, time, tokens: 900);
        first.Complete(100);
        Assert.Equal(Zero, (await Reserve(pacer, time, tokens: 800)).Waited);
        Assert.Equal(TimeSpan.FromSeconds(60), (await Reserve(pacer, time, tokens: 200)).Waited);
    }

    [Fact]
    public async Task RecordResend_InternalResend_CountsAsARequestWithoutWaiting_PRV020()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(Limits(requests: 2));
        await Reserve(pacer, time);
        pacer.RecordResend();
        Assert.Equal(TimeSpan.FromSeconds(60), (await Reserve(pacer, time)).Waited);
    }

    [Fact]
    public async Task ReserveAsync_EmptyWindow_AdmitsEvenAboveTheCeiling_PRV021()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(Limits(tokens: 100));
        Assert.Equal(Zero, (await Reserve(pacer, time, tokens: 1_000_000)).Waited);
    }

    [Fact]
    public async Task ReserveAsync_LargeScreenshot_DoesNotStallTheNextRequest_PRV020()
    {
        var request = new ModelRequest("m", [new ChatMessage(MessageRole.User, new ContentPart[] { ImagePart.FromBytes(new byte[1 << 20], "image/png") })]);
        var estimate = PaceCostEstimator.Estimate(request, TransportOptions.Default);
        Assert.Equal(1500 + 4, estimate); // (16 chars overhead) / 4 + 1500 per image; bytes never encoded
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(Limits(tokens: 30_000));
        await Reserve(pacer, time, estimate);
        Assert.Equal(Zero, (await Reserve(pacer, time, estimate)).Waited);
    }

    [Fact]
    public async Task ReserveAsync_ExhaustedRemaining_WaitsForTheResetWithA60sCap_PRV021()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        var now = time.GetUtcNow();
        pacer.Observe(QuotaSnapshot.Empty with { RemainingRequests = 1, RequestsResetAt = now.AddSeconds(20) });
        var notices = new List<TransportNotice>();
        Assert.Equal(TimeSpan.FromSeconds(20), (await Reserve(pacer, time, notices: notices)).Waited);
        Assert.Equal([new TransportNotice.PaceWait(20), new TransportNotice.PaceWait(5)], notices); // refreshed every 15 s

        pacer.Observe(QuotaSnapshot.Empty with { RemainingTokens = 5, TokensResetAt = time.GetUtcNow().AddSeconds(500) });
        Assert.Equal(TimeSpan.FromSeconds(60), (await Reserve(pacer, time, tokens: 50)).Waited);
    }

    [Fact]
    public async Task ReserveAsync_ShortWait_SendsNoNotice_PRV020()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(QuotaSnapshot.Empty with { RemainingRequests = 0, RequestsResetAt = time.GetUtcNow().AddMilliseconds(800) });
        var notices = new List<TransportNotice>();
        Assert.Equal(TimeSpan.FromMilliseconds(800), (await Reserve(pacer, time, notices: notices)).Waited);
        Assert.Empty(notices);
    }

    [Fact]
    public async Task ReserveAsync_CancelDuringThePaceWait_ReturnsStoppedAndReleasesTheSlot_PRV068()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        pacer.Observe(Limits(requests: 1));
        await Reserve(pacer, time);
        using var cts = new CancellationTokenSource();
        var waiting = pacer.ReserveAsync(1, null, cts.Token);
        await cts.CancelAsync();
        Assert.IsType<PaceReservation.Stopped>(await waiting);
        time.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(Zero, (await Reserve(pacer, time)).Waited); // the cancelled slot was given back
    }

    [Fact]
    public async Task ObserveThrottle_LearnsSeventyPercentOfTheLastMinute_PRV021()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        for (var i = 0; i < 10; i++)
        {
            await Reserve(pacer, time, tokens: 100);
            time.Advance(TimeSpan.FromSeconds(1));
        }
        pacer.ObserveThrottle();
        Assert.Equal(7, pacer.RequestCeiling);
        Assert.Equal(700, pacer.TokenCeiling);
    }

    [Fact]
    public async Task LearnedCeilings_RelaxEvery5MinutesAndAreDiscardedAboveDouble_PRV021()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        for (var i = 0; i < 10; i++)
        {
            await Reserve(pacer, time, tokens: 100);
        }
        pacer.ObserveThrottle(); // 7 requests, 700 tokens
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(9, pacer.RequestCeiling); // ceil(7 * 1.25)
        Assert.Equal(875, pacer.TokenCeiling);
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(15, pacer.RequestCeiling); // 9 -> 12 -> 15
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(19, pacer.RequestCeiling); // 19 is not above 2 x 10 yet
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Null(pacer.RequestCeiling); // 24 > 20 and 2138 > 2000 tokens: discarded
        Assert.Null(pacer.TokenCeiling);
    }

    [Fact]
    public async Task Ceilings_SmallerOfHeaderAndLearned_Wins_PRV021()
    {
        var time = new FakeTime();
        var pacer = new RateLimitPacer(TransportOptions.Default, time);
        for (var i = 0; i < 10; i++)
        {
            await Reserve(pacer, time, tokens: 100);
        }
        pacer.ObserveThrottle(); // learned: 7 requests, 700 tokens
        pacer.Observe(Limits(requests: 5, tokens: 10_000));
        Assert.Equal(5, pacer.RequestCeiling);
        Assert.Equal(700, pacer.TokenCeiling);
    }

    [Fact]
    public void PacerRegistry_PairsAreIndependentAndShared_PRV020()
    {
        var registry = new PacerRegistry(TransportOptions.Default, new FakeTime());
        Assert.Same(registry.For("conn-a", "m1"), registry.For("conn-a", "m1"));
        Assert.NotSame(registry.For("conn-a", "m1"), registry.For("conn-a", "m2"));
        Assert.NotSame(registry.For("conn-a", "m1"), registry.For("conn-b", "m1"));
    }
}

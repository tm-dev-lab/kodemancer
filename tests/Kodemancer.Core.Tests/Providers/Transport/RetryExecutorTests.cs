using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class RetryExecutorTests
{
    private static ProviderError.HttpStatus Http(int status, string? code = null) => new ProviderError.HttpStatus(status, ProviderCode.TryCreate(code));

    private static ProviderError.BadResponse Bad(BadResponseKind kind, string? code = null) => new ProviderError.BadResponse(kind, ProviderCode.TryCreate(code));

    /// <summary>Runs a scripted sequence of attempts; records the clock at each attempt and every notice.</summary>
    private sealed class Script(params Result<string, AttemptFailure>[] outcomes)
    {
        public FakeTime Time { get; } = new();

        public List<DateTimeOffset> Attempts { get; } = [];

        public List<TransportNotice> Notices { get; } = [];

        public Task<Result<string, ProviderError>> Run(CancellationToken cancellationToken = default)
        {
            var executor = new RetryExecutor(TransportOptions.Default, Time);
            return Time.Drive(executor.RunAsync<string>((n, _) =>
            {
                Attempts.Add(Time.GetUtcNow());
                var index = Math.Min(n - 1, outcomes.Length - 1);
                return Task.FromResult(outcomes[index]);
            }, Notices.Add, cancellationToken));
        }

        /// <summary>Seconds waited before each retry.</summary>
        public double[] Waits => Attempts.Zip(Attempts.Skip(1), (a, b) => (b - a).TotalSeconds).ToArray();
    }

    private static Result<string, AttemptFailure> Fail(ProviderError error, double? retryAfter = null, bool delivered = false) =>
        new AttemptFailure(error, retryAfter is { } s ? TimeSpan.FromSeconds(s) : null, delivered);

    private static Result<string, AttemptFailure> Ok() => "ok";

    [Fact]
    public async Task RunAsync_503Then503ThenSuccess_WaitsTwoThenEight_PRV014()
    {
        var script = new Script(Fail(Http(503)), Fail(Http(503)), Ok());
        Assert.Equal("ok", (await script.Run()).Value);
        Assert.Equal([2, 8], script.Waits);
    }

    [Fact]
    public async Task RunAsync_RetryAfter5Then600_WaitsFiveThenCapSixty_PRV014()
    {
        var script = new Script(Fail(Http(503), 5), Fail(Http(503), 600), Ok());
        await script.Run();
        Assert.Equal([5, 60], script.Waits);
    }

    [Fact]
    public async Task RunAsync_TransientExhausted_ReturnsTheFirstFailureAfterFourRequests_PRV014()
    {
        var script = new Script(Fail(Http(502, "primeira")), Fail(Http(503)), Fail(Http(504)), Fail(Http(500)));
        var result = await script.Run();
        Assert.Equal(Http(502, "primeira"), result.Error);
        Assert.Equal(4, script.Attempts.Count);
        Assert.Equal([2, 8, 30], script.Waits);
    }

    [Fact]
    public async Task RunAsync_TransientExhaustedAfterAThrottle_ReturnsTheThrottle_PRV014()
    {
        var script = new Script(Fail(Http(429)), Fail(Http(503)), Fail(Http(503)), Fail(Http(503)), Fail(Http(503)));
        var result = await script.Run();
        Assert.Equal(Http(429), result.Error);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(422)]
    [InlineData(501)]
    public async Task RunAsync_ConfigStatus_IsNotRetried_PRV013(int status)
    {
        var script = new Script(Fail(Http(status)), Ok());
        Assert.Equal(Http(status), (await script.Run()).Error);
        Assert.Single(script.Attempts);
    }

    [Theory]
    [InlineData(LimitKind.Billing)]
    [InlineData(LimitKind.SpendLimit)]
    [InlineData(LimitKind.DailyQuota)]
    public async Task RunAsync_AccountLimit_PausesWithoutRetry_PRV023(LimitKind kind)
    {
        var script = new Script(Fail(new ProviderError.Limit(kind), 1), Ok());
        Assert.Equal(new ProviderError.Limit(kind), (await script.Run()).Error);
        Assert.Single(script.Attempts);
        Assert.Empty(script.Notices);
    }

    [Theory]
    [InlineData(BadResponseKind.TooLarge)]
    [InlineData(BadResponseKind.UnsupportedStatus)]
    public async Task RunAsync_TooLargeOrUnsupportedStatus_IsNotRetried_PRV010_PRV016(BadResponseKind kind)
    {
        var script = new Script(Fail(Bad(kind)), Ok());
        await script.Run();
        Assert.Single(script.Attempts);
    }

    [Fact]
    public async Task RunAsync_IdleTimeoutAfterDelta_IsNotRetried_PRV015()
    {
        var script = new Script(Fail(new ProviderError.Timeout(), delivered: true), Ok());
        Assert.IsType<ProviderError.Timeout>((await script.Run()).Error);
        Assert.Single(script.Attempts);
    }

    [Fact]
    public async Task RunAsync_ConnectionDropAfterDelta_IsRetriedAsTransportWithNotice_PRV015()
    {
        var script = new Script(Fail(new ProviderError.ConnectFailed(), delivered: true), Ok());
        Assert.Equal("ok", (await script.Run()).Value);
        Assert.Equal([new TransportNotice.Retry("transport", 1, 2)], script.Notices);
    }

    [Fact]
    public async Task RunAsync_ConnectionDropAfterDelta_StopsAtTheBadResponseLimit_PRV015()
    {
        var script = new Script(Fail(new ProviderError.ConnectFailed(), delivered: true));
        Assert.Equal(Bad(BadResponseKind.Transport), (await script.Run()).Error);
        Assert.Equal(3, script.Attempts.Count);
    }

    [Fact]
    public async Task RunAsync_ResponseFailedThenSuccess_IsRetriedWithNotice_PRV016()
    {
        var script = new Script(Fail(Bad(BadResponseKind.ProviderError, "server_error"), delivered: true), Ok());
        Assert.Equal("ok", (await script.Run()).Value);
        Assert.Equal([2], script.Waits);
        Assert.Equal([new TransportNotice.Retry("provider_error", 1, 2)], script.Notices);
    }

    [Fact]
    public async Task RunAsync_BadResponseExhausted_ReturnsTheLastFailureAfterThreeRequests_PRV016()
    {
        var script = new Script(Fail(Bad(BadResponseKind.Incomplete, "content_filter")), Fail(Bad(BadResponseKind.Empty)), Fail(Bad(BadResponseKind.NoFinal)));
        Assert.Equal(Bad(BadResponseKind.NoFinal), (await script.Run()).Error);
        Assert.Equal([2, 8], script.Waits);
        Assert.Equal([new TransportNotice.Retry("empty", 2, 2)], script.Notices.Skip(1));
    }

    [Fact]
    public async Task RunAsync_ThrottleExhausted_ReturnsTheLastFailureAfterSevenRequests_PRV017()
    {
        var script = new Script(Fail(Http(429)));
        Assert.Equal(Http(429), (await script.Run()).Error);
        Assert.Equal(7, script.Attempts.Count);
        Assert.Equal([5, 15, 30, 60, 60, 60], script.Waits);
        Assert.Equal(230, script.Waits.Sum());
    }

    [Fact]
    public async Task RunAsync_ThrottleRetryAfter_ReplacesTheWaitCappedAt120_PRV017()
    {
        var script = new Script(Fail(Http(429), 7), Fail(Http(429), 500), Ok());
        await script.Run();
        Assert.Equal([7, 120], script.Waits);
    }

    [Fact]
    public async Task RunAsync_ThrottleAfterDelta_IsStillRetried_PRV017()
    {
        var script = new Script(Fail(Bad(BadResponseKind.Throttled, "no_capacity"), delivered: true), Ok());
        Assert.Equal("ok", (await script.Run()).Value);
        Assert.Equal([5], script.Waits);
    }

    [Fact]
    public async Task RunAsync_LongThrottleWait_RenewsTheNoticeEvery15Seconds_PRV018()
    {
        var script = new Script(Fail(Http(429), 40), Ok());
        await script.Run();
        Assert.Equal(
            [new TransportNotice.ThrottleWait("HTTP 429", 40, 1, 6), new TransportNotice.ThrottleWait("HTTP 429", 25, 1, 6), new TransportNotice.ThrottleWait("HTTP 429", 10, 1, 6)],
            script.Notices);
        Assert.Equal([40], script.Waits);
    }

    [Fact]
    public async Task RunAsync_ThrottleNotice_UsesTheSanitizedCodeAndNoRemoteText_PRV018()
    {
        var script = new Script(Fail(Bad(BadResponseKind.Throttled, "No_Capacity"), 30), Ok());
        await script.Run();
        Assert.Equal(
            [new TransportNotice.ThrottleWait("no_capacity", 30, 1, 6), new TransportNotice.ThrottleWait("no_capacity", 15, 1, 6)],
            script.Notices);
    }

    [Fact]
    public async Task RunAsync_CancelDuringThrottleWait_ReturnsTheCauseWithoutAnotherRequest_PRV068()
    {
        using var cts = new CancellationTokenSource();
        var time = new FakeTime();
        var attempts = 0;
        var executor = new RetryExecutor(TransportOptions.Default, time);
        var run = executor.RunAsync<string>((_, _) =>
        {
            attempts++;
            return Task.FromResult<Result<string, AttemptFailure>>(new AttemptFailure(Http(429)));
        }, null, cts.Token);
        time.Advance(TimeSpan.FromSeconds(2)); // mid-wait, no real sleeping
        await cts.CancelAsync();
        var result = await run;
        Assert.Equal(Http(429), result.Error);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Next_DeliveredOutputWith5xx_GivesUp_PRV015()
    {
        var policy = new RetryPolicy(TransportOptions.Default);
        Assert.Equal(new RetryDecision.GiveUp(Http(503)), policy.Next(new AttemptFailure(Http(503), DeliveredOutput: true)));
    }
}

using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Transport;

public class StreamCutTrackerTests
{
    private static readonly string Key = "conn-" + "secret-value-77";

    private static StreamCutTracker Create(FakeTime time, long promptEstimate = 100) =>
        new(TransportOptions.Default, time, new SecretRedactor([Key]), promptEstimate);

    [Fact]
    public void Diagnose_IdleTimeoutAfterSomeText_IsACutWithEstimatedUsage_PRV056()
    {
        var time = new FakeTime();
        var tracker = Create(time);
        tracker.OnEvent("response.output_text.delta");
        tracker.OnGenerated("hello world!", visible: true);
        tracker.OnBytes(120);
        time.Advance(TimeSpan.FromMilliseconds(1500));

        var cut = tracker.Diagnose(new ProviderError.Timeout());

        Assert.NotNull(cut);
        Assert.Equal("timeout", cut.Reason);
        Assert.Equal(1500, cut.ElapsedMs);
        Assert.Equal(120, cut.BytesReceived);
        Assert.Equal(1, cut.EventsReceived);
        Assert.Equal(12, cut.GeneratedChars);
        Assert.Equal("hello world!", cut.Head);
        Assert.True(cut.UsageEstimated);
        Assert.Equal(new Usage(100, 3, 0, 0, null), cut.Usage);
    }

    [Fact]
    public void Diagnose_ReportedUsage_WinsOverTheEstimate_PRV056()
    {
        var tracker = Create(new FakeTime());
        tracker.OnEvent("message_delta");
        tracker.OnUsage(new Usage(10, 20, 0, 0, null));
        var cut = tracker.Diagnose(new ProviderError.BadResponse(BadResponseKind.NoFinal));
        Assert.Equal(new Usage(10, 20, 0, 0, null), cut?.Usage);
        Assert.False(cut?.UsageEstimated);
    }

    [Fact]
    public void Diagnose_NoEventsAndNoUsage_RecordsNoCost_PRV056()
    {
        var cut = Create(new FakeTime()).Diagnose(new ProviderError.ConnectFailed());
        Assert.NotNull(cut);
        Assert.Equal("transport", cut.Reason);
        Assert.Null(cut.Usage);
    }

    [Theory]
    [InlineData(BadResponseKind.ProviderError)]
    [InlineData(BadResponseKind.Throttled)]
    public void Diagnose_ProviderErrorOrThrottledEvent_IsNotACut_PRV056(BadResponseKind kind) =>
        Assert.Null(Create(new FakeTime()).Diagnose(new ProviderError.BadResponse(kind)));

    [Fact]
    public void Diagnose_HttpErrorsConfigAndLimits_AreNotCuts_PRV056()
    {
        var tracker = Create(new FakeTime());
        Assert.Null(tracker.Diagnose(new ProviderError.HttpStatus(500)));
        Assert.Null(tracker.Diagnose(new ProviderError.InvalidConfig("x")));
        Assert.Null(tracker.Diagnose(new ProviderError.Limit(LimitKind.Billing)));
    }

    [Fact]
    public void Diagnose_LongTextWithKey_IsBoundedAndRedacted_PRV056_PRV007()
    {
        var tracker = Create(new FakeTime());
        tracker.OnEvent("delta");
        tracker.OnGenerated(new string('a', 2040) + Key + new string('b', 10_000), visible: true);
        tracker.OnGenerated(new string('c', 2040) + Key, visible: true);
        var cut = tracker.Diagnose(new ProviderError.BadResponse(BadResponseKind.TooLarge))!;
        Assert.True(cut.Head.Length <= 2048 && cut.Tail.Length <= 2048);
        Assert.DoesNotContain("secret-value", cut.Head, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-value", cut.Tail, StringComparison.Ordinal);
        Assert.EndsWith("***", cut.Tail, StringComparison.Ordinal);
        Assert.StartsWith(new string('a', 2040) + "***", cut.Head, StringComparison.Ordinal);
    }

    [Fact]
    public void OnEvent_ManyKinds_KeepsTop8AndSanitizesAndOverflowsToOther_PRV056()
    {
        var tracker = Create(new FakeTime());
        for (var i = 0; i < 70; i++)
        {
            tracker.OnEvent($"kind {i}!");
        }
        for (var i = 0; i < 10; i++)
        {
            tracker.OnEvent("kind<3>");
        }
        var cut = tracker.Diagnose(new ProviderError.Timeout())!;
        Assert.Equal(8, cut.TopEventKinds.Count);
        Assert.Equal(new EventKindCount("kind3", 11), cut.TopEventKinds[0]);
        Assert.Equal(new EventKindCount("other", 6), cut.TopEventKinds[1]);
        Assert.All(cut.TopEventKinds, k => Assert.Matches("^[A-Za-z0-9_.-]{1,64}$", k.Kind));
    }

    [Fact]
    public void OnGenerated_EmptyOrToolArguments_DoNotMarkDelivered_PRV015_PRV055()
    {
        var tracker = Create(new FakeTime());
        tracker.OnGenerated("", visible: true);
        tracker.OnGenerated("{\"path\":", visible: false);
        tracker.OnBytes(500);
        Assert.False(tracker.DeliveredOutput);
        tracker.OnGenerated("hi", visible: true);
        Assert.True(tracker.DeliveredOutput);
    }
}

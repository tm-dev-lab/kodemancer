using Kodemancer.Testing.Fakes;

namespace Kodemancer.Testing.Tests.Fakes;

public sealed class ManualTimeProviderTests
{
    [Fact]
    public void Advance_RunsDueTimersInOrderAndMovesTheClock()
    {
        var time = new ManualTimeProvider();
        var start = time.GetUtcNow();
        var fired = new List<string>();
        using var late = time.CreateTimer(_ => fired.Add("late"), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
        using var early = time.CreateTimer(_ => fired.Add("early"), null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        time.Advance(TimeSpan.FromMilliseconds(1500));
        Assert.Equal(["early"], fired);
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(["early", "late"], fired);
        Assert.Equal(start + TimeSpan.FromMilliseconds(2500), time.GetUtcNow());
    }

    [Fact]
    public void Change_PushesTheDueTimeBack()
    {
        var time = new ManualTimeProvider();
        var count = 0;
        using var timer = time.CreateTimer(_ => count++, null, TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);

        time.Advance(TimeSpan.FromMilliseconds(900));
        timer.Change(TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
        time.Advance(TimeSpan.FromMilliseconds(900));

        Assert.Equal(0, count);
        time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, count);
    }

    [Fact]
    public void Periodic_FiresEachPeriodUntilDisposed()
    {
        var time = new ManualTimeProvider();
        var count = 0;
        var timer = time.CreateTimer(_ => count++, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));

        time.Advance(TimeSpan.FromSeconds(3));
        timer.Dispose();
        time.Advance(TimeSpan.FromSeconds(3));

        Assert.Equal((3, 0), (count, time.ActiveTimers));
    }
}

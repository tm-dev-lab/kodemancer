using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Board;

/// <summary>The mockups' project ("invoicer") from <c>tests/fixtures/app/</c>: the base layer plus a frame's layer.</summary>
internal static class AppFixtures
{
    /// <summary>Frame 2: 012 running, T03 waits on a command approval.</summary>
    public static FixtureRepo Live() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-live"));

    /// <summary>Frame 5: 012 not running, T03 delivered, T04 blocked after three rejections.</summary>
    public static FixtureRepo Blocked() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-blocked"));

    /// <summary>
    /// M3-24: 012 in Autonomous (its own consent, $15.00), not running; T03 delivered after one decision taken alone, T04 in
    /// review after two (the gap2/AutonomousConsent inset's card).
    /// </summary>
    public static FixtureRepo DecidedAlone() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-decided-alone"));

    /// <summary>Specs, the queued 011, the planning 013 and the idea; 012 is planned but not approved.</summary>
    public static FixtureRepo Base() => FixtureRepo.Build(Layer("invoicer"));

    /// <summary>The run lock in <c>invoicer-live</c> names PID 4242 started at 13:00; this probe reports it alive.</summary>
    public static SnapshotOptions Options(decimal? cap = 15.00m, bool lockAlive = true) =>
        new() { CapUsd = cap, Probe = new FakeProbe(lockAlive) };

    public static ProjectSnapshot Read(FixtureRepo repo, SnapshotOptions? options = null)
    {
        var read = ProjectSnapshotReader.Read(repo.Root, options ?? Options());
        Assert.True(read.IsSuccess, read.IsSuccess ? null : read.Error.ToString());
        return read.Value;
    }

    private static string Layer(string name) => FixtureRepo.SourcePath("tests/fixtures/app/" + name);

    private sealed class FakeProbe(bool alive) : IProcessProbe
    {
        public int CurrentPid => 1;

        public DateTimeOffset? StartTimeOf(int pid) =>
            alive && pid == 4242 ? new DateTimeOffset(2026, 12, 10, 13, 0, 0, TimeSpan.Zero) : null;
    }
}

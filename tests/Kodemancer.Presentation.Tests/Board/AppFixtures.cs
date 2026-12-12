using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Board;

/// <summary>The mockups' project ("invoicer") from <c>tests/fixtures/app/</c>: the base layer plus a frame's layer.</summary>
internal static class AppFixtures
{
    /// <summary>
    /// M3-23 (gap2/Intake): "ledgerly", a project with code and notes for other AI tools that has never used Kodemancer
    /// (no <c>.kodemancer</c>, no integration branch), checked out so its Git state is clean.
    /// </summary>
    public static FixtureRepo Ledgerly() => FixtureRepo.BuildCheckedOut(Layer("ledgerly"));

    /// <summary>M3-23 (gap2/IntakeResult): ledgerly after its analysis: <c>.kodemancer/project.md</c>, not checked yet.</summary>
    public static FixtureRepo LedgerlyProfile() => FixtureRepo.BuildCheckedOut(Layer("ledgerly"), Layer("ledgerly-profile"));

    /// <summary>
    /// M3-23 (gap2/IntakeEdges A): invoicer as cloned on another computer: 010 delivered (its spec in the checkout), 012's
    /// plan commit with its five tasks and two of them integrated, and no local state.
    /// </summary>
    public static FixtureRepo Clone() => FixtureRepo.Build(Layer("invoicer-clone"));

    /// <summary>Frame 2: 012 running, T03 waits on a command approval.</summary>
    public static FixtureRepo Live() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-live"));

    /// <summary>Frame 5: 012 not running, T03 delivered, T04 blocked after three rejections.</summary>
    public static FixtureRepo Blocked() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-blocked"));

    /// <summary>
    /// M3-24: 012 in Autonomous (its own consent, $15.00), not running; T03 delivered after one decision taken alone, T04 in
    /// review after two (the gap2/AutonomousConsent inset's card).
    /// </summary>
    public static FixtureRepo DecidedAlone() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-decided-alone"));

    /// <summary>M3-24 UI part B (gap3/AutonomousRunning): frame 2's running 012 with its own consent ($15.00).</summary>
    public static FixtureRepo Autonomous() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-live"), Layer("invoicer-autonomous"));

    /// <summary>M3-24 UI part B (gap3/SpendingWarning): the Autonomous 012 at $12.04 of its $15.00 limit.</summary>
    public static FixtureRepo Spend80() =>
        FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-live"), Layer("invoicer-autonomous"), Layer("invoicer-spend-80"));

    /// <summary>M3-22j: the live run with T03 proving (the app runs its proof).</summary>
    public static FixtureRepo LiveProving() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-live"), Layer("invoicer-live-proving"));

    /// <summary>M3-22j: the live run with T03 in review (the reviewer works on it).</summary>
    public static FixtureRepo LiveReviewing() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-live"), Layer("invoicer-live-reviewing"));

    /// <summary>
    /// M3-09: frame 2's running 012 with its spend log ($4.68: claude-opus-4-5, gpt-5 and the unpriced local qwen3-coder at
    /// $0) ending in a line cut by a crash, and the price records that say qwen3-coder has no price.
    /// </summary>
    public static FixtureRepo LiveCost() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-live"), Layer("invoicer-live-cost"));

    /// <summary>
    /// M3-24 UI part B (gap3/Parked): 012 stopped at its $15.00 limit (T03 waits on the budget, $15.02 spent), and 011, with its own
    /// consent ($10.00), runs next (its lock names PID 4242).
    /// </summary>
    public static FixtureRepo Parked() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-parked"));

    /// <summary>M3-22d (gap4/BoardStopped, StuckPanel): Export invoices as CSV stopped on its own, task 3 stuck after its rewrite; nothing else runs.</summary>
    public static FixtureRepo Stopped() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-stopped"));

    /// <summary>M3-10 (gap1/Escalations B): 012 stopped, T03 wants two files outside its plan.</summary>
    public static FixtureRepo NeedsScope() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-needs-scope"));

    /// <summary>M3-10 (gap1/Escalations C): 012 stopped, T03 asks a question.</summary>
    public static FixtureRepo Question() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-question"));

    /// <summary>M3-11 (gap1/HostSetupCopy): 012's T03 waits for a host setup: one command, several, or several after a failed check.</summary>
    public static FixtureRepo HostSetup(string? over = null) => over is null
        ? FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-host-setup"))
        : FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-host-setup"), Layer("invoicer-host-setup-" + over));

    /// <summary>M3-10 (gap1/Escalations D): 012 stopped, the reviewer says T03 weakened existing checks (approved otherwise).</summary>
    public static FixtureRepo Weakened() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-weakened"));

    /// <summary>M3-12 (main/Review): 012 not running, T03 delivered on its second try, with its receipt in the integration commit.</summary>
    public static FixtureRepo Review() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-review"));

    /// <summary>
    /// M3-12: as <see cref="Review"/>, and T04 tested and approved, being added (Guided). M3-34: T04 changed
    /// <c>web/src/strings.ts</c>, outside its scope, allowed by the person ("Allowed by you"). M3-37: was the Supervised layer.
    /// </summary>
    public static FixtureRepo ReviewApproved() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-review"), Layer("invoicer-review-approved"));

    /// <summary>Specs, the queued 011, the planning 013 and the idea; 012 is planned but not approved.</summary>
    /// <summary>M3-13: every task of 012 delivered, the final check due; then each of its outcomes.</summary>
    public static FixtureRepo Final(params string[] more) =>
        FixtureRepo.Build([Layer("invoicer"), Layer("invoicer-review"), Layer("invoicer-final"), .. more.Select(Layer)]);

    public static FixtureRepo FinalMet() => Final("invoicer-final-met");

    /// <summary>M3-13: every goal met, the hand-off not done yet (the feature is still in progress).</summary>
    public static FixtureRepo FinalPassed() => Final("invoicer-final-passed");

    /// <summary>M3-22i: FinalMet with the try-it the final check confirmed (gap5 FinalReportTryIt a) and the README it came from.</summary>
    public static FixtureRepo TryIt() => Final("invoicer-final-met", "invoicer-try-it");

    public static FixtureRepo FinalFallback() => Final("invoicer-final-met", "invoicer-final-fallback");

    /// <summary>M3-38 (gap3/GitName): finished and checked, the hand-off waiting for the person's name and email.</summary>
    public static FixtureRepo FinalIdentity() => Final("invoicer-final-met", "invoicer-final-identity");

    public static FixtureRepo FinalFix() => Final("invoicer-final-fix");

    /// <summary>M3-37: a fix proposed and not confirmed yet (a run stopped in between); the next run confirms it by itself.</summary>
    public static FixtureRepo FinalFixProposed() => Final("invoicer-final-fix-proposed");

    /// <summary>M3-13: the fix did not make goal 3 hold; the feature completed held (main not changed, gap2/StatesB).</summary>
    public static FixtureRepo FinalFailed() => Final("invoicer-final-failed");

    /// <summary>Review F-01: a test failed on the finished work before and after the fix; no goal was judged; held.</summary>
    public static FixtureRepo FinalRerunFailed() => Final("invoicer-final-rerun-failed");

    /// <summary>M3-33 (gap3/HeldPlanFix 3): held as in <see cref="FinalFailed"/>, with a fix proposed (T07) and $0.21 spent planning it.</summary>
    public static FixtureRepo HeldFix() => Final("invoicer-final-failed", "invoicer-held-fix");

    /// <summary>M3-33 (gap3/HeldPlanFix 5): the final check could not run on the five finished tasks; held, nothing to fix.</summary>
    public static FixtureRepo FinalNotRun() => Final("invoicer-final-not-run");

    public static FixtureRepo Base() => FixtureRepo.Build(Layer("invoicer"));

    /// <summary>M3-14 (Main): 015 planned after two answered questions (one with a note), its plan checked, $0.93 spent planning.</summary>
    public static FixtureRepo Planning() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-planning"));

    /// <summary>M3-14 (PlannerStates D): 015's tasks T02 and T03 wait for each other, T03 chains two commands, goal 3 is unchecked.</summary>
    public static FixtureRepo PlanningProblems() => FixtureRepo.Build(Layer("invoicer"), Layer("invoicer-planning"), Layer("invoicer-planning-problems"));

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

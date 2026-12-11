using Kodemancer.Core.Permissions;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-10: the one list of what waits for the human (gap1/NeedsYou), read from the mockups' project: the kind of each item, its
/// stable key, its words, its order ("Paused work first, then the longest wait") and the runner's options behind its panel.
/// </summary>
public sealed class NeedsYouListTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 10, 14, 0, 0, TimeSpan.Zero);

    internal static LiveApproval Approval(string id, DateTimeOffset since, string command = "node scripts/seed-invoices.mjs --count 80000",
        bool file = false, bool always = false, IReadOnlyList<PendingPart>? parts = null) =>
        new(new PendingApproval(id, "p", AgentRole.Developer, "T03", command, always, always ? null : "arbitrary")
        {
            IsFileWrite = file,
            OnceOnly = file,
            Reason = "not on the allowed list",
            Parts = parts ?? [],
        }, since, "012");

    [Fact]
    public void Build_Blocked_IsStuckWithoutAWaitTime_NoStrongerTryAfterDeep()
    {
        using var repo = AppFixtures.Blocked();
        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));

        var item = Assert.Single(NeedsYouList.Build(snap, []));

        Assert.Equal(("wait:012/T04/rejections", WaitKind.Stuck, "Export invoices as CSV", "T04"), (item.Key, item.Kind, item.Feature, item.TaskId));
        Assert.Equal((NeedsYouText.Stuck(3), (DateTimeOffset?)null, false, true), (item.Title, item.Since, item.PausedHere, item.OnLane));
        Assert.Equal(NeedsYouText.NavStuck + " · Export invoices as CSV", item.Nav);
        // The last try ran on Deep (COMPLEX): the runner offers no stronger try (Q12), so the panel has none.
        Assert.Equal(["retry", "revise_task"], item.Item!.Facts!.Options.Select(o => o.Id));
    }

    [Fact]
    public void Build_Parked_IsTheBudgetWithItsLimitAndWaitTime()
    {
        using var repo = AppFixtures.Parked();
        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));

        var item = Assert.Single(NeedsYouList.Build(snap, []));

        Assert.Equal((WaitKind.Budget, "T03"), (item.Kind, item.TaskId));
        Assert.Equal("A feature was stopped by its $15.00 spending limit", item.Title);
        Assert.Equal(new DateTimeOffset(2026, 12, 10, 13, 58, 0, TimeSpan.Zero), item.Since);
        Assert.Equal("$15.00", NeedsYouList.Limit(item.Lane));
    }

    [Fact]
    public void Build_Escalations_KindsWordsAndOptions()
    {
        using var scope = AppFixtures.NeedsScope();
        using var question = AppFixtures.Question();
        using var weakened = AppFixtures.Weakened();

        var s = Assert.Single(NeedsYouList.Build(AppFixtures.Read(scope, AppFixtures.Options(lockAlive: false)), []));
        var q = Assert.Single(NeedsYouList.Build(AppFixtures.Read(question, AppFixtures.Options(lockAlive: false)), []));
        var w = Assert.Single(NeedsYouList.Build(AppFixtures.Read(weakened, AppFixtures.Options(lockAlive: false)), []));

        Assert.Equal((WaitKind.Scope, NeedsYouText.OutsidePlan(2)), (s.Kind, s.Title));
        Assert.Equal(["allow_files", "continue", "revise_task"], s.Item!.Facts!.Options.Select(o => o.Id)); // M3-34
        Assert.Equal((WaitKind.Question, NeedsYouText.HasQuestion), (q.Kind, q.Title));
        Assert.Equal((WaitKind.WeakenedChecks, NeedsYouText.WeakenedChecks), (w.Kind, w.Title));
        Assert.Equal(["retry"], w.Item!.Facts!.Options.Select(o => o.Id)); // M3-36: never "accept"
    }

    [Fact]
    public void Build_LiveApprovals_ComeFirst_OldestFirst_ThenTheFiles()
    {
        using var repo = AppFixtures.Blocked();
        var snap = AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false));

        var items = NeedsYouList.Build(snap, [Approval("r2", At), Approval("r1", At.AddMinutes(-3), file: true)]);

        Assert.Equal(["cmd:r1", "cmd:r2", "wait:012/T04/rejections"], items.Select(i => i.Key));
        Assert.Equal([WaitKind.ProtectedFile, WaitKind.Command, WaitKind.Stuck], items.Select(i => i.Kind));
        Assert.All(items.Take(2), i => Assert.True(i.PausedHere));
    }

    [Fact]
    public void Build_NoSnapshot_IsEmpty() => Assert.Empty(NeedsYouList.Build(null, [Approval("r1", At)]));

    [Theory]
    [InlineData("docs/api.md, CHANGELOG.md: adds the export", new[] { "docs/api.md", "CHANGELOG.md" }, "adds the export")]
    [InlineData("a.md: why", new[] { "a.md" }, "why")]
    [InlineData("no paths here", new string[0], null)]
    public void ScopeFiles_ExecutorDetail_PathsThenReason(string detail, string[] files, string? reason)
    {
        Assert.Equal(files, NeedsYouList.ScopeFiles(detail));
        Assert.Equal(reason, NeedsYouList.ScopeReason(detail));
    }

    [Fact]
    public void Questions_PlannerQuestions_ListedApartNeverCounted()
    {
        using var repo = AppFixtures.Live();
        var snap = AppFixtures.Read(repo);

        var row = Assert.Single(NeedsYouList.Questions(snap));

        Assert.Equal(("013", "Multi-currency totals", NeedsYouText.PlanQuestions(2)), (row.SpecId, row.Title, row.Text));
        Assert.Empty(NeedsYouList.Build(snap, []));
    }

    /// <summary>The owner's M3-26 decision (no OS sandbox): the Autonomous consent says plainly how commands run.</summary>
    [Fact]
    public void CommandsBody_SaysCommandsRunAsYou_NoSandboxClaim_M3_26()
    {
        Assert.StartsWith("Commands run as you on this computer.", AutonomyText.CommandsBody, StringComparison.Ordinal);
        Assert.DoesNotContain("sandbox", AutonomyText.CommandsBody, StringComparison.OrdinalIgnoreCase);
    }
}

using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-22l (owner's second run): the runner stores a wait as "&lt;code&gt;: &lt;detail&gt;", and the question panel showed it raw
/// ("question: Task T04 needs …") with the question again and a bare "question" behind Show details. The records here are in the
/// runner's own format, read through the real snapshot reader.
/// </summary>
public sealed class QuestionPanelTextTests
{
    private const string OwnerQuestion = "Task T04 needs ConflictError defined in src/petshop/errors.py, which is outside this task's scope ... "
        + "Grant write access to src/petshop/errors.py ...?";

    private static readonly DateTimeOffset At = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    /// <summary>T03 parks as <c>TaskRun.Park</c> writes it.</summary>
    private static void Park(string root, NeedsYouRecord record)
    {
        var store = new StateStore(new DeliveryPaths(root));
        var snap = store.Load("012").Value;
        var tasks = snap.State!.Tasks.Select(t => t.TaskId != "T03" ? t : t with
        {
            Status = DeliveryTaskStatus.NeedsYou,
            ResumeStatus = DeliveryTaskStatus.InProgress,
            NeedsYou = [record],
        }).ToList();
        Assert.True(store.Save(snap.State with { Tasks = tasks }, snap.Hash).IsSuccess);
    }

    private static DecisionPanelViewModel Panel(Testing.Repos.FixtureRepo repo)
    {
        var item = Assert.Single(NeedsYouList.Build(AppFixtures.Read(repo, AppFixtures.Options(lockAlive: false)), []));
        return new DecisionPanelViewModel(item, repo.Root, (_, _, _, _, _, _) => null, new FakeLauncher());
    }

    [Fact]
    public void Panel_RunnerQuestionRecord_ShowsTheQuestionOncePlainWithoutItsCode()
    {
        using var repo = AppFixtures.Question();
        Park(repo.Root, new NeedsYouRecord(NeedsYouKind.Question, "question: " + OwnerQuestion, At));

        var panel = Panel(repo);

        Assert.Equal(NeedsYouText.HasQuestion, panel.Title);
        Assert.Equal(OwnerQuestion, panel.Quote);
        Assert.Contains(NeedsYouText.TaskLine("Stream large exports in pages of 1,000"), panel.Details);
        Assert.DoesNotContain(panel.Details, l => l.Contains("Task T04 needs", StringComparison.Ordinal)); // not repeated
        Assert.DoesNotContain("question", panel.Details); // no bare code word
        Assert.DoesNotContain(panel.Details, l => l.StartsWith("question", StringComparison.Ordinal));
    }

    [Fact]
    public void Panel_QuestionStoredWithoutCode_ShownAsStored()
    {
        using var repo = AppFixtures.Question();

        var panel = Panel(repo);

        Assert.Equal("The invoice list already has an Export menu for PDF. Should CSV go inside it, or be its own button?", panel.Quote);
        Assert.DoesNotContain("question", panel.Details);
    }

    /// <summary>The same stored prefix reached the scope panel's reason ("docs/api.md: why" instead of "why").</summary>
    [Fact]
    public void Panel_RunnerScopeRecord_ReasonWithoutCodeOrPaths()
    {
        using var repo = AppFixtures.NeedsScope();
        Park(repo.Root, new NeedsYouRecord(NeedsYouKind.NeedsScope, "needs_scope: docs/api.md, CHANGELOG.md: the guide must change", At));

        var panel = Panel(repo);

        Assert.StartsWith("The guide must change", panel.Body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("needs_scope", panel.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(NeedsYouKind.Question, "question: A or B?", "A or B?")]
    [InlineData(NeedsYouKind.NeedsScope, "needs_scope: a.md: why", "a.md: why")]
    [InlineData(NeedsYouKind.Question, "A or B?", "A or B?")]
    [InlineData(NeedsYouKind.Budget, "spec_budget: spent 15.02 USD", "spec_budget: spent 15.02 USD")]
    [InlineData(NeedsYouKind.HostSetup, "host_setup_verify_failed: v18", "host_setup_verify_failed: v18")]
    public void WaitDetail_StripsOnlyTheKindsOwnCode(NeedsYouKind kind, string stored, string expected) =>
        Assert.Equal(expected, ProjectSnapshotReader.WaitDetail(new NeedsYouRecord(kind, stored, At)));
}

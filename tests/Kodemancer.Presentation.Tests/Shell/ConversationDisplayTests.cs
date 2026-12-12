using System.Reflection;
using System.Text.RegularExpressions;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Hosting.Delivery;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-14: the plan as words (Main, PlannerStates D) and the plan's reading from disk. Principle 10 on the main path: no
/// spec or task id, model, tier or token count; codes and tiers stay behind Show details.
/// </summary>
public sealed partial class ConversationDisplayTests
{
    [Fact]
    public void Read_CheckedPlan_HasTheAnswersTheTasksInOrderAndThePlanningSpend()
    {
        using var repo = AppFixtures.Planning();

        var s = PlanReader.Read(repo.Root, "015");

        Assert.Null(s.Problem);
        Assert.Equal(PlannerPhase.Checked, s.Phase);
        Assert.False(s.AwaitsAnswers);
        Assert.False(s.Approved);
        Assert.Equal(0.93m, s.PlanningUsd);
        Assert.Equal(["T01", "T02", "T03", "T04", "T05"], s.Plan!.Tasks.Select(t => t.Id));
        Assert.Empty(s.Plan.Report.Errors);
        Assert.Equal(2, s.Answers.Count);
        Assert.Null(s.Consent);
    }

    [Fact]
    public void Read_ApprovedFeature_IsApprovedWithoutPlannerProgress()
    {
        using var repo = AppFixtures.Base();

        var s = PlanReader.Read(repo.Root, "011");

        Assert.True(s.Approved);
        Assert.Null(s.Phase);
        Assert.Equal("Rate-limit login attempts", s.Title);
    }

    [Fact]
    public void Read_Idea_HasNoPlan()
    {
        using var repo = AppFixtures.Base();

        var s = PlanReader.Read(repo.Root, "014");

        Assert.Null(s.Plan);
        Assert.Null(s.Problem);
    }

    [Fact]
    public void Read_PlanWithErrors_IsInIdOrder()
    {
        using var repo = AppFixtures.PlanningProblems();

        var s = PlanReader.Read(repo.Root, "015");

        Assert.Equal(["T01", "T02", "T03", "T04", "T05"], s.Plan!.Tasks.Select(t => t.Id));
        Assert.NotEmpty(s.Plan.Report.Errors);
    }

    [Fact]
    public void Pane_ApprovedFeature_WaitsForItsTurn()
    {
        using var repo = AppFixtures.Base();

        var pane = ConversationDisplay.Pane(PlanReader.Read(repo.Root, "011"))!;

        Assert.Equal(ConversationText.ApprovedPaneEyebrow, pane.Eyebrow);
        Assert.Equal("Worth knowing", pane.WarningsTitle); // M3-22d: nothing left to approve
    }

    [Fact]
    public void Pane_TaskWithSetup_PrepareTheProjectRowNotInTheTests_M3_22d()
    {
        using var repo = AppFixtures.Planning();
        var file = Path.Combine(repo.Root, ".kodemancer", "specs", "015", "tasks", "T02.md");
        File.WriteAllText(file, File.ReadAllText(file).Replace("proof:", "setup: [npm ci]\nsetup_inputs: [package-lock.json]\nproof:", StringComparison.Ordinal));

        var pane = ConversationDisplay.Pane(PlanReader.Read(repo.Root, "015"))!;

        Assert.Equal("npm test -- src/statements/pdf.test.ts", pane.Tasks[1].Tests);
        Assert.Equal(("npm ci", true), (pane.Setup, pane.HasSetup));
        Assert.Equal("Prepare the project: npm ci, run by the app before each task's tests, approved with the plan", pane.SetupName);        Assert.Equal("Worth knowing before you approve", pane.WarningsTitle);
    }

    [Fact]
    public void Pane_NoPlanYet_IsNull()
    {
        using var repo = AppFixtures.Base();

        Assert.Null(ConversationDisplay.Pane(PlanReader.Read(repo.Root, "013")));
    }

    [Fact]
    public void Pane_DetailsCarryTheTierTestsFilesAndKnowHow()
    {
        using var repo = AppFixtures.Planning();

        var row = ConversationDisplay.Pane(PlanReader.Read(repo.Root, "015"))!.Tasks[1];

        Assert.Equal(("How hard: Complex", "npm test -- src/statements/pdf.test.ts", "src/statements/pdf.*", "pdf-layout (for the builder, new)", true),
            (row.Difficulty, row.Tests, row.Files, row.KnowHow, row.HasKnowHow));
        Assert.Equal("Task 2, Lay out the statement as a PDF, After task 1 · Proof: npm test -- src/statements/pdf.test.ts", row.Name);
    }

    [Fact]
    public void RowsDigest_ChangesOnlyWhenTheRowsDo()
    {
        using var repo = AppFixtures.Planning();
        var a = ConversationDisplay.Pane(PlanReader.Read(repo.Root, "015"))!;
        var b = ConversationDisplay.Pane(PlanReader.Read(repo.Root, "015"))!;
        using var other = AppFixtures.PlanningProblems();
        var c = ConversationDisplay.Pane(PlanReader.Read(other.Root, "015"))!;

        Assert.Equal(a.RowsDigest, b.RowsDigest);
        Assert.NotEqual(a.RowsDigest, c.RowsDigest);
    }

    /// <summary>Every M2-05 check has its own plain sentence (none falls back to the generic one).</summary>
    [Fact]
    public void Issue_EveryPlanCheckCode_HasItsOwnSentence()
    {
        var fallback = ConversationText.Issue("no_such_code", null);
        var codes = typeof(PlanCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!).ToList();

        Assert.NotEmpty(codes);
        foreach (var code in codes)
            Assert.NotEqual(fallback, ConversationText.Issue(code, null));
    }

    [Fact]
    public void Issue_OfATask_StartsWithItsNumber() =>
        Assert.Equal("Task 3: one check runs two commands in one line; each check must be one command.", ConversationText.Issue(PlanCodes.ProofShellOperator, 3));

    [Theory]
    [InlineData(PlannerEnd.Cancelled, "x", ConversationText.StoppedTitle)]
    [InlineData(PlannerEnd.BudgetExceeded, "x", ConversationText.LimitReachedTitle)]
    [InlineData(PlannerEnd.Failed, PlannerCodes.PlannerUnavailable, ConversationText.NoServiceReadyTitle)]
    [InlineData(PlannerEnd.Failed, PlannerCodes.PlannerStopped, ConversationText.ServiceStoppedTitle)]
    [InlineData(PlannerEnd.Failed, PlanService.NoCommits, ConversationText.NoCommitsTitle)]
    [InlineData(PlannerEnd.Failed, DeliveryCodes.IoError, ConversationText.CouldNotGoOnTitle)]
    public void Failure_ByEndAndCode_HasItsTitle(PlannerEnd end, string code, string title) =>
        Assert.Equal(title, ConversationText.Failure(end, code).Title);

    [Theory]
    [InlineData(1, "One question before I write the plan.")]
    [InlineData(3, "Three questions before I write the plan.")]
    public void QuestionsFirst_CountsInWords(int count, string expected) => Assert.Equal(expected, ConversationText.QuestionsFirst(count));

    [Theory]
    [InlineData(new[] { 2 }, "After task 2")]
    [InlineData(new[] { 2, 3 }, "After tasks 2 and 3")]
    [InlineData(new[] { 1, 2, 4 }, "After tasks 1, 2 and 4")]
    public void After_ListsTheTasks(int[] numbers, string expected) => Assert.Equal(expected, ConversationText.After(numbers));

    [Theory]
    [InlineData(1, "One thing to fix before you can approve", "Fix the problem first")]
    [InlineData(2, "Two things to fix before you can approve", "Fix the two problems first")]
    public void Problems_CountInWords(int count, string title, string reason) =>
        Assert.Equal((title, reason), (ConversationText.ThingsToFix(count), ConversationText.FixFirst(count)));

    public static TheoryData<string> Fixtures => ["planning", "problems", "questions"];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task MainPath_HasNoIdsModelsTiersOrTokens(string fixture)
    {
        using var repo = fixture switch
        {
            "planning" => AppFixtures.Planning(),
            "problems" => AppFixtures.PlanningProblems(),
            _ => AppFixtures.Base(),
        };
        var rig = new ConversationRig();
        await rig.ViewModel.OpenAsync(repo.Root, fixture == "questions" ? "013" : "015");
        var vm = rig.ViewModel;

        var words = new List<string> { vm.Eyebrow, vm.Title, vm.Intro, vm.PlanLine, vm.ProblemsTitle, vm.ApproveReason, vm.PlanningCost, vm.AnswersHint };
        words.AddRange(vm.Questions.SelectMany(q => new[] { q.Heading, q.Text, q.Why }.Concat(q.Options.Select(o => o.Name))));
        if (vm.Pane is { } pane)
        {
            words.AddRange([pane.Eyebrow, pane.Title, pane.Limit, pane.KnowHow]);
            words.AddRange(pane.Goals.Select(g => g.Text));
            words.AddRange(pane.Tasks.SelectMany(t => new[] { t.Name, t.After }));
            words.AddRange(pane.Errors.Concat(pane.Warnings).Select(i => i.Text));
        }

        Assert.Contains(words, w => w.Length > 0);
        foreach (var text in words)
            Assert.False(Engine().IsMatch(text), $"{fixture}: \"{text}\" shows an engine term");
    }

    /// <summary>Spec ids of the fixtures, task ids, models, tier names, tokens (as on the Board).</summary>
    [GeneratedRegex(@"(?<![\d,.])0\d\d\b|\bT\d+\b|gpt|claude|gemini|NORMAL|COMPLEX|Standard|Deep\b|Quick\b|tokens?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Engine();
}

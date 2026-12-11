using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>
/// M3-14, gap2/NewFeature: the New feature flyout (Start planning, Save as idea), the scripted planner of the UI scenes,
/// the <c>--planner</c> launch option and the staggered motion of the plan rows and the answered options.
/// </summary>
public sealed class NewFeatureTests
{
    private readonly List<(string Root, string SpecId, string Request)> _started = [];
    private int _saved;

    private NewFeatureViewModel Flyout(int connections = 1) =>
        new(new FakeConnections(connections), new ManualTimeProvider(ShellHarness.Now), (root, specId, request) =>
        {
            _started.Add((root, specId, request));
            return Task.CompletedTask;
        }, () => _saved++);

    [Fact]
    public async Task StartPlanning_HandsTheTrimmedRequestOnAndCloses()
    {
        using var repo = AppFixtures.Base();
        var vm = Flyout();
        vm.Open(repo.Root, somethingRuns: true);
        Assert.True(vm.SomethingRuns);
        Assert.False(vm.StartPlanningCommand.CanExecute(null));

        vm.Text = "  Dark theme for PDF invoices.\nKeep light as the default.  ";
        await vm.StartPlanningCommand.ExecuteAsync(null);

        Assert.Equal([(repo.Root, "015", "Dark theme for PDF invoices.\nKeep light as the default.")], _started);
        Assert.False(vm.IsOpen);
        Assert.Equal(string.Empty, vm.Text);
    }

    [Fact]
    public void NoService_StartPlanningIsOffButAnIdeaCanBeSaved()
    {
        using var repo = AppFixtures.Base();
        var vm = Flyout(connections: 0);
        vm.Open(repo.Root, somethingRuns: false);
        vm.Text = "Archive invoices\nolder than 7 years";

        Assert.True(vm.NeedsService);
        Assert.False(vm.StartPlanningCommand.CanExecute(null));
        Assert.True(vm.SaveAsIdeaCommand.CanExecute(null));

        vm.SaveAsIdeaCommand.Execute(null);

        Assert.Equal(1, _saved);
        Assert.False(vm.IsOpen);
        var spec = File.ReadAllText(new DeliveryPaths(repo.Root).SpecFile("015"));
        Assert.Contains("Archive invoices older than 7 years", spec, StringComparison.Ordinal); // ideas are one line
        Assert.Contains("status: IDEA", spec, StringComparison.Ordinal);
        Assert.Empty(_started);
    }

    [Fact]
    public void SaveAsIdea_Fails_ShowsTheCodeAndKeepsTheText()
    {
        using var repo = AppFixtures.Base();
        var vm = Flyout();
        vm.Open(repo.Root, somethingRuns: false);
        vm.Text = "Archive old invoices";
        File.WriteAllText(Path.Combine(repo.Root, ".kodemancer", "specs", "015"), "a file where the folder goes");

        vm.SaveAsIdeaCommand.Execute(null);

        Assert.NotNull(vm.Problem);
        Assert.Equal(ConversationText.NotSaved, vm.ProblemText);
        Assert.True(vm.IsOpen);
        Assert.Equal("Archive old invoices", vm.Text);
        Assert.Equal(0, _saved);
    }

    [Fact]
    public async Task PlannerBusy_StartPlanningIsOffWithTheReasonAndTheTextStays()
    {
        using var repo = AppFixtures.Base();
        var vm = Flyout();
        vm.Open(repo.Root, somethingRuns: false);
        vm.Text = "Dark theme for PDF invoices.";

        vm.PlannerBusy = true;

        Assert.True(vm.ShowBusy);
        Assert.False(vm.StartPlanningCommand.CanExecute(null));
        await vm.StartPlanningCommand.ExecuteAsync(null);
        Assert.Empty(_started);
        Assert.Equal("Dark theme for PDF invoices.", vm.Text);
        Assert.True(vm.IsOpen);

        vm.PlannerBusy = false;

        Assert.True(vm.StartPlanningCommand.CanExecute(null));
        await vm.StartPlanningCommand.ExecuteAsync(null);
        Assert.Equal([(repo.Root, "015", "Dark theme for PDF invoices.")], _started);
    }

    [Fact]
    public void PlannerBusy_WithoutAService_TheServiceIsTheReasonShown()
    {
        using var repo = AppFixtures.Base();
        var vm = Flyout(connections: 0);
        vm.Open(repo.Root, somethingRuns: false);

        vm.PlannerBusy = true;

        Assert.True(vm.NeedsService);
        Assert.False(vm.ShowBusy);
    }

    [Fact]
    public void Close_KeepsTheTextForTheNextOpen()
    {
        using var repo = AppFixtures.Base();
        var vm = Flyout();
        vm.Open(repo.Root, somethingRuns: false);
        vm.Text = "Half a thought";

        vm.Close();
        vm.Open(repo.Root, somethingRuns: false);

        Assert.Equal("Half a thought", vm.Text);
    }

    [Fact]
    public async Task ScriptedPlanner_Hold_RunsUntilStopped()
    {
        var planner = new ScriptedPlanner(ScriptedPlanner.Hold);
        using var cts = new CancellationTokenSource();

        var call = planner.RunAsync(new PlanCall("root", "015"), cts.Token);
        await Task.Delay(20);
        Assert.False(call.IsCompleted);
        await cts.CancelAsync();

        Assert.Equal(PlannerEnd.Cancelled, (await call).End);
    }

    [Fact]
    public async Task ScriptedPlanner_Busy_FailsAtOnceAndApprovesNothing()
    {
        var planner = new ScriptedPlanner(ScriptedPlanner.Busy);

        var r = await planner.RunAsync(new PlanCall("root", "015"), CancellationToken.None);

        Assert.Equal((PlannerEnd.Failed, PlannerCodes.PlannerStopped), (r.End, r.Code));
        Assert.NotNull((await planner.ApproveAsync("root", "015")).Error);
    }

    [Fact]
    public async Task NoPlanner_SaysNoServiceIsReady()
    {
        var r = await NoPlanner.Instance.RunAsync(new PlanCall("root", "015"), CancellationToken.None);

        Assert.Equal(PlannerCodes.PlannerUnavailable, r.Code);
    }

    [Theory]
    [InlineData("hold")]
    [InlineData("busy")]
    public void Parse_Planner_ReadsTheScript(string script) => Assert.Equal(script, LaunchOptions.Parse(["--screenshot", "--planner", script]).Value.PlannerScript);

    [Fact]
    public void Parse_UnknownPlannerScript_IsInvalidArgument() =>
        Assert.Equal(LaunchCodes.InvalidArgument, LaunchOptions.Parse(["--planner", "real"]).Error.Code);

    [Theory]
    [InlineData(MotionMoment.PlannerMessage, MotionKind.FadeRise, 180)]
    [InlineData(MotionMoment.PlanRowFills, MotionKind.FadeRise, 180)]
    [InlineData(MotionMoment.AnswerResolves, MotionKind.CrossFade, 240)]
    public void Moments_M314_AreTheCatalogs(MotionMoment moment, MotionKind kind, double ms)
    {
        var spec = MotionCatalog.For(moment, reduced: false);

        Assert.Equal((kind, ms, MotionEasing.Decelerate), (spec.Kind, spec.Duration.TotalMilliseconds, spec.Easing));
    }

    [Fact]
    public void Staggered_EachRow40msAfterTheOneAbove()
    {
        var delays = Enumerable.Range(0, 4).Select(i => MotionCatalog.Staggered(MotionMoment.PlanRowFills, i, reduced: false).Delay.TotalMilliseconds);

        Assert.Equal([0.0, 40.0, 80.0, 120.0], delays);
    }

    [Fact]
    public void Staggered_Reduced_AllTogetherWithoutMovement()
    {
        var spec = MotionCatalog.Staggered(MotionMoment.PlanRowFills, 3, reduced: true);

        Assert.Equal((MotionKind.CrossFade, 0.0), (spec.Kind, spec.Delay.TotalMilliseconds));
    }
}

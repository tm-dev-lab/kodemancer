namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-28: the app builds. Approving a plan starts it at once when nothing else is building ("You approve the plan, then it
/// runs."), with the simulated model that holds every call (<c>--runs hold</c>: never a provider, never Credential Manager);
/// a run the command line holds is shown as such while the app starts nothing; opening a project starts nothing (Continue).
/// </summary>
public sealed partial class Scenes
{
    /// <summary>Approve plan on the Conversation: the Board opens with the feature building, the chip reads Building.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Run_ApprovedPlan_IsBuilding(string theme) =>
        Run("run", "approved-building", new Launch(theme, 1440, 900), "board:content", world =>
        {
            world.BuildingAi();
            var path = world.Project("invoicer", "invoicer", "invoicer-planning");
            File.Delete(Path.Combine(path, ".kodemancer", "state", "011.json")); // nothing else in line: 015 is the one approved
            return new Launch(theme, 1440, 900) { Path = path, SpendCap = 15.00m, Planner = "hold", Runs = "hold" };
        }, act: app =>
        {
            app.Press("Open Monthly statement for each customer");
            app.WaitFor("conversation:plan");
            app.Press("Approve plan");
        }, before: "board:no-feature", settle: app =>
        {
            app.WaitForReport("run", "building");
            app.WaitForReport("pause", "pause");
            app.WaitForReport("board", "T01:Building,"); // the lane drawn for 015 (SimulatedRunSceneTests reads the same)
        });

    /// <summary>A command-line run holds the project: the lane says so, the app starts nothing (M2-29).</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Run_CommandLineRun_InProgress(string theme) =>
        Run("run", "command-line", new Launch(theme, 1440, 900), "board:content", world =>
        {
            world.BuildingAi();
            var path = Running(world);
            return new Launch(theme, 1440, 900) { Path = path, SpendCap = 15.00m, Runs = "hold" };
        }, settle: app => app.WaitForReport("run", "elsewhere"));

    /// <summary>
    /// Owner (M3-28): opening a project never starts spending by itself. The feature left part-way shows Continue; the click
    /// builds it with the held model.
    /// </summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Run_StoppedFeature_WaitsForContinue(string theme) =>
        Run("run", "continue", new Launch(theme, 1440, 900), "board:content", world =>
        {
            world.BuildingAi();
            var path = world.Project("invoicer", "invoicer", "invoicer-live"); // 012 left part-way, no run holds it
            return new Launch(theme, 1440, 900) { Path = path, SpendCap = 15.00m, Runs = "hold" };
        }, settle: app => app.WaitForReport("run", "ready"), after: app =>
        {
            app.Press("Continue");
            app.WaitForReport("run", "building");
        });
}

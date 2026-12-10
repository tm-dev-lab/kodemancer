namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-24 UI part B (gap3): the Autonomous states drawn in batch 3. Running (dark and light), the 80% notice, paused through
/// the title bar's Pause (the pause file written, the chip reading Paused, Resume removing it) and a feature that stopped at
/// its spending limit while the next one runs.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>gap3/AutonomousRunning: the chip starts with "Autonomous", the run line says it runs on its own, Pause is shown.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Autonomous_Running(string theme) =>
        Run("autonomous", "running", new Launch(theme, 1440, 900), "board:content", world =>
        {
            var path = world.Project("invoicer", "invoicer", "invoicer-live", "invoicer-autonomous");
            world.LiveRun(path, "012");
            return new Launch(theme, 1440, 900) { Path = path }; // the consent's $15.00 is the limit (review F-02)
        }, settle: app =>
        {
            app.WaitForReport("mode", "autonomous");
            app.WaitForReport("pause", "pause");
        });

    /// <summary>gap3/SpendingWarning: $12.04 of $15.00, the notice in the lane and both bars amber (the flyout is not captured).</summary>
    [Fact]
    public void Autonomous_SpendingWarning() =>
        Run("spending", "warning", Dark, "board:content", world =>
        {
            var path = world.Project("invoicer", "invoicer", "invoicer-live", "invoicer-autonomous", "invoicer-spend-80");
            world.LiveRun(path, "012");
            return Dark with { Path = path }; // the consent's limit binds, so the raise takes effect (review F-02)
        }, settle: app => app.WaitForReport("notice", "spend-80"));

    /// <summary>
    /// gap3/Paused: "Pause all work" in the title bar writes <c>state/project.pause.json</c> and reads Pausing… while the run
    /// finishes its step; once the run stops (its lock released) the chip reads Paused and the banner offers Resume. After the
    /// capture, "Resume all work" removes the file.
    /// </summary>
    [Fact]
    public void Autonomous_Paused()
    {
        var project = string.Empty;
        SceneWorld? scene = null;
        Run("paused", string.Empty, Dark, "board:content", world =>
        {
            scene = world;
            project = world.Project("invoicer", "invoicer", "invoicer-live", "invoicer-autonomous");
            world.LiveRun(project, "012");
            return Dark with { Path = project };
        }, act: app =>
        {
            app.WaitForReport("pause", "pause");
            app.Press("Pause all work");
            app.WaitForReport("pause", "pausing");
            Assert.True(File.Exists(PauseFile(project)), "Pause writes the pause file");
            scene!.EndRun(project, "012"); // the run stops at its safe point
        }, settle: app =>
        {
            app.WaitForReport("pause", "paused");
            app.WaitUntil(() => app.BoundsOf("Autonomous, Paused", FlaUI.Core.Definitions.ControlType.Text) is not null,
                () => "the chip never read Paused");
        }, after: app =>
        {
            app.Press("Resume all work");
            app.WaitUntil(() => !File.Exists(PauseFile(project)), () => "Resume left the pause file");
        });
    }

    /// <summary>
    /// gap3/Parked: Export invoices as CSV stopped at its $15.00 limit and waits for you; Rate-limit login attempts runs (its
    /// own $10.00 limit). The stopped row's one action is "Raise the limit". Review F-02: no launch cap, so each feature's consent
    /// is the limit in force and raising it really takes effect.
    /// </summary>
    [Fact]
    public void Autonomous_Parked() =>
        Run("parked", string.Empty, Dark, "board:content", world =>
        {
            var path = world.Project("invoicer", "invoicer", "invoicer-parked");
            world.LiveRun(path, "011");
            return Dark with { Path = path }; // the consent's limit binds, so the raise takes effect (review F-02)
        }, settle: app => app.WaitForReport("parked", "012"));

    private static string PauseFile(string project) => Path.Combine(project, ".kodemancer", "state", "project.pause.json");
}

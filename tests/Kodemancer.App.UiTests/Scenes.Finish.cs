namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-13 (frames 7 and 8, gap2/FinalReport, gap2/StatesB): the end of a feature on the invoicer project. Every planned task
/// of 012 is on its branch; the layers give the final check's outcomes and the hand-off's. No run, no model: the pages read
/// Git and the state files only, and each is reached the way a person reaches it (the Board's links, then the page's own).
/// </summary>
public sealed partial class Scenes
{
    /// <summary>Frame 7 while the proofs run again: the steps listed, the goals not judged yet. A run holds the feature.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_Rerunning(string theme) =>
        Run("final-check", "rerunning", new Launch(theme, 1440, 900), "final-check:rerunning", world =>
        {
            var launch = Finish(world, theme);
            world.LiveRun(launch.Path!, "012");
            return launch;
        }, OpenFinalCheck, before: "board:content");

    /// <summary>Frame 7, every goal met with its evidence, the hand-off next: "Open the delivery".</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_AllMet(string theme) =>
        Run("final-check", "all-met", new Launch(theme, 1440, 900), "final-check:all-met", world => Finish(world, theme, "invoicer-final-passed"),
            OpenFinalCheck, before: "board:content");

    /// <summary>Frame 7, a goal not met: the fix card, confirmed automatically (Guided), its task on the board.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_FixCard(string theme) =>
        Run("final-check", "fix", new Launch(theme, 1440, 900), "final-check:fix", world => Finish(world, theme, "invoicer-final-fix"),
            OpenFinalCheck, before: "board:content");

    /// <summary>gap2/StatesB: the fix did not meet the goal either; Kodemancer stopped and main was not changed (held).</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_SecondFailure(string theme) =>
        Run("final-check", "still-not-met", new Launch(theme, 1440, 900), "final-check:still-not-met", world => Finish(world, theme, "invoicer-final-failed"),
            app =>
            {
                OpenDelivery(app);
                app.WaitFor("delivery:held");
                app.Press("See the final check");
            }, before: "board:no-feature");

    /// <summary>Review F-01, held: a test failed on the finished work before and after the fix; the goals read not checked.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_HeldRerunFailed(string theme) =>
        Run("final-check", "rerun-failed", new Launch(theme, 1440, 900), "final-check:still-not-met", world => Finish(world, theme, "invoicer-final-rerun-failed"),
            app =>
            {
                OpenDelivery(app);
                app.WaitFor("delivery:held");
                app.Press("See the final check");
            }, before: "board:no-feature");

    /// <summary>Frame 8: delivered to main, proven; per-task commits and spend, "main advanced to".</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_Delivered(string theme) =>
        Run("delivery", "delivered", new Launch(theme, 1440, 900), "delivery:delivered", world => Finish(world, theme, "invoicer-final-met"),
            OpenDelivery, before: "board:no-feature");

    /// <summary>Frame 8's fallback: files in the way; the reason, the exact command and folder, Copy, Check again, Open folder.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_Fallback(string theme) =>
        Run("delivery", "left-as-is", new Launch(theme, 1440, 900), "delivery:left-as-is",
            world => Finish(world, theme, "invoicer-final-met", "invoicer-final-fallback"), app =>
            {
                OpenDelivery(app);
                app.WaitFor("delivery:left-as-is");
                app.Press("Show details · a command to do it yourself");
            }, before: "board:no-feature");

    /// <summary>M3-38 (gap3/GitName G1): the delivery waits for the name and email; the form opens by itself.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_IdentityForm(string theme) =>
        Run("delivery", "identity-form", new Launch(theme, 1440, 900), "delivery:identity-form", world => Identity(world, theme), app =>
        {
            OpenDelivery(app);
            app.WaitFor("delivery:identity-form");
            app.Type("Your name", "Ana Souza");
            app.Type("Your email", "ana@invoicer.app");
        }, before: "board:no-feature");

    /// <summary>G2: the email has no @; the one-line error, nothing written.</summary>
    [Fact]
    public void Finish_IdentityEmailError() =>
        Run("delivery", "identity-error", new Launch("dark", 1440, 900), "delivery:identity-error", world => Identity(world, "dark"), app =>
        {
            OpenDelivery(app);
            app.WaitFor("delivery:identity-form");
            app.Type("Your name", "Ana Souza");
            app.Type("Your email", "ana.invoicer.app");
            app.Press("Save");
        }, before: "board:no-feature", check: world => Assert.DoesNotContain("ana", world.GlobalGitConfig(), StringComparison.Ordinal));

    /// <summary>G3: saved (in the scene's private global config only); the green bar, and the delivery goes on by itself.</summary>
    [Fact]
    public void Finish_IdentitySaved() =>
        Run("delivery", "identity-saved", new Launch("dark", 1440, 900), "delivery:saved", world => Identity(world, "dark"), app =>
        {
            OpenDelivery(app);
            app.WaitFor("delivery:identity-form");
            app.Type("Your name", "Ana Souza");
            app.Type("Your email", "ana@invoicer.app");
            app.Press("Save");
        }, before: "board:no-feature", check: world => Assert.Contains("ana@invoicer.app", world.GlobalGitConfig(), StringComparison.Ordinal));

    private static Launch Identity(SceneWorld world, string theme)
    {
        world.Identity(set: false);
        return Finish(world, theme, "invoicer-final-met", "invoicer-final-identity");
    }

    /// <summary>gap2/FinalReport (M3-00b): the final report of the delivered feature.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_Report(string theme) =>
        Run("report", "content", new Launch(theme, 1440, 900), "report:content", world => Finish(world, theme, "invoicer-final-met"), app =>
        {
            OpenDelivery(app);
            app.WaitFor("delivery:delivered");
            app.Press("Open the report");
        }, before: "board:no-feature");

    /// <summary>M3-22i (gap5 FinalReportTryIt a, b, c): the report's "Try it": the README's steps, a part to use, nothing to run.</summary>
    [Theory]
    [InlineData("dark", "invoicer-try-it", "run")]
    [InlineData("light", "invoicer-try-it", "run")]
    [InlineData("dark", "invoicer-try-it-library", "library")]
    [InlineData("dark", "invoicer-try-it-none", "none")]
    public void Finish_ReportTryIt(string theme, string layer, string kind) =>
        Run("report", "try-it-" + kind, new Launch(theme, 1440, 900), "report:content",
            world => Finish(world, theme, layer == "invoicer-try-it" ? new[] { "invoicer-final-met", layer } : new[] { "invoicer-final-met", "invoicer-try-it", layer }), app =>
            {
                OpenDelivery(app);
                app.WaitFor("delivery:delivered");
                app.Press("Open the report");
            }, before: "board:no-feature");

    /// <summary>M3-27's follow-up: a model with no price spent on the feature; the lane says so, never a silent $0.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Finish_UnpricedOnTheBoard(string theme) =>
        Run("board", "unpriced", new Launch(theme, 1440, 900), "board:content", world => Finish(world, theme, "invoicer-unpriced"));

    private static void OpenFinalCheck(AppSession app) => app.Press("See the final check");

    private static void OpenDelivery(AppSession app) => app.Press("Open the delivery");

    private static Launch Finish(SceneWorld world, string theme, params string[] more) =>
        new Launch(theme, 1440, 900) { Path = world.Project("invoicer", ["invoicer", "invoicer-review", "invoicer-final", .. more]), SpendCap = 15.00m };
}

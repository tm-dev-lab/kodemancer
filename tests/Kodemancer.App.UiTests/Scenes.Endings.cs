namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-22h (gap5): the end of a feature on the invoicer project. The Board's final-check panel while a run holds the feature
/// (every step waiting: a scene hosts no run, so no event moves them), the panel once every goal is met, the Final report that
/// opens by itself on the idle Board, and the ending banner on another page. The endings come from the scene switch
/// <c>--ending</c> (no run, no model, no Windows notification: a screenshot run has none).
/// </summary>
public sealed partial class Scenes
{
    /// <summary>gap5/BoardFinalCheck (dark) and BoardFinalCheckLight: every task delivered, the final check running.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Board_FinalCheckRunning(string theme) =>
        Run("board", "final-check", new Launch(theme, 1440, 900), "board:content", world =>
        {
            var launch = Finish(world, theme);
            world.LiveRun(launch.Path!, "012");
            return launch;
        }, settle: app => WaitForText(app, "All tasks delivered · Final check running"));

    /// <summary>gap5/BoardFinalCheckMet: every goal is met, the run adding it to the project.</summary>
    [Fact]
    public void Board_FinalCheckMet() =>
        Run("board", "final-check-met", Dark, "board:content", world =>
        {
            var launch = Finish(world, "dark", "invoicer-final-passed");
            world.LiveRun(launch.Path!, "012");
            return launch;
        }, settle: app => WaitForText(app, "Every goal is met · Adding it to your project"));

    /// <summary>gap5/DeliveredTransition: delivered while the Board is idle in front: the Final report opens by itself.</summary>
    [Fact]
    public void Ending_DeliveredOnTheBoard_OpensTheReport() =>
        Run("ending", "report-opens", Dark, "report:content",
            world => Finish(world, "dark", "invoicer-final-met") with { Ending = "delivered@board" });

    /// <summary>gap5/DeliveredBanner, DeliveredBannerSettingsLight: delivered while another page is in front: the banner.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Ending_DeliveredBanner(string theme) =>
        Run("ending", "delivered-banner", new Launch(theme, 1440, 900), "settings", world => Ending(world, theme, "delivered", "invoicer-final-met"),
            app => app.Navigate("Settings"), before: "board:no-feature", settle: app => app.WaitForReport("ending", "ending:delivered"));

    /// <summary>gap5/DeliveredBannerFailed: the first gap, fixed by itself; "See the final check".</summary>
    [Fact]
    public void Ending_GapBanner() =>
        Run("ending", "gap-banner", Dark, "settings", world => Ending(world, "dark", "gap", "invoicer-final-fix"),
            app => app.Navigate("Settings"), before: "board:content", settle: app => app.WaitForReport("ending", "ending:gap"));

    /// <summary>gap5 (held, words only): still not met, the feature on hold; "Open the delivery".</summary>
    [Fact]
    public void Ending_HeldBanner() =>
        Run("ending", "held-banner", Dark, "settings", world => Ending(world, "dark", "held", "invoicer-final-failed"),
            app => app.Navigate("Settings"), before: "board:no-feature", settle: app => app.WaitForReport("ending", "ending:held"));

    private static Launch Ending(SceneWorld world, string theme, string ending, string layer)
    {
        world.AiServices();
        return Finish(world, theme, layer) with { Ending = ending, SettingsScene = "ok" };
    }

    private static void WaitForText(AppSession app, string name) =>
        app.WaitUntil(() => app.BoundsOf(name) is not null, () => $"\"{name}\" is not on screen");
}

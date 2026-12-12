using FlaUI.Core.Definitions;

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-22j (gap5): who is working, on the invoicer's running 012. The live block on the card in flight (the builder, the reviewer,
/// the app testing), its "Building now" flyout, and the narrow forms. Who works and the steps come from the scene switch
/// <c>--working</c> (a scene hosts no run and calls no model): the events a hosted run would raise.
/// </summary>
public sealed partial class Scenes
{
    private const string BuildingName = "Building with Haiku 5.5, high effort.";

    /// <summary>gap5/BoardWhoIsWorking (dark) and BoardWhoIsWorkingLight: the builder's block on T03.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Board_WhoIsWorking(string theme) =>
        Run("board", "who-is-working", new Launch(theme, 1440, 900), "board:content",
            world => new Launch(theme, 1440, 900) { Path = Running(world), SpendCap = 15.00m, Working = "builder" },
            settle: app => WaitForBlock(app, BuildingName));

    /// <summary>gap5/BoardWhoIsWorkingFlyout: the block pressed opens "Building now" (Esc closes it).</summary>
    [Fact]
    public void Board_WhoIsWorkingFlyout() =>
        Run("board", "who-is-working-flyout", Dark, "board:content",
            world => Dark with { Path = Running(world), SpendCap = 15.00m, Working = "builder" },
            act: app =>
            {
                WaitForBlock(app, BuildingName);
                app.PressStartingWith(BuildingName);
            },
            settle: app => WaitForText(app, "Building now"));

    /// <summary>The reviewer's block (the reviewer's model, its own steps).</summary>
    [Fact]
    public void Board_WhoIsWorking_Reviewer() =>
        Run("board", "who-is-working-reviewer", Dark, "board:content",
            world => Dark with { Path = Live(world, "invoicer-live-reviewing"), SpendCap = 15.00m, Working = "reviewer" },
            settle: app => WaitForBlock(app, "Reviewing with Opus 5.5, high effort."));

    /// <summary>Testing: the app runs the proof itself ("run by Kodemancer", no model).</summary>
    [Fact]
    public void Board_WhoIsWorking_Testing() =>
        Run("board", "who-is-working-testing", Dark, "board:content",
            world => Dark with { Path = Live(world, "invoicer-live-proving"), SpendCap = 15.00m, Working = "testing" },
            settle: app => WaitForBlock(app, "Testing, run by Kodemancer."));

    /// <summary>gap5/WhoIsWorkingNarrow: narrower cards keep the role and the model; the name stays whole for Narrator.</summary>
    [Theory]
    [InlineData(1024, 768)]
    [InlineData(480, 540)]
    public void Board_WhoIsWorkingNarrow(int width, int height) =>
        Run("board", $"who-is-working-narrow-{width}", new Launch("dark", width, height), "board:content",
            world => new Launch("dark", width, height) { Path = Running(world), SpendCap = 15.00m, Working = "builder" },
            settle: app => WaitForBlock(app, BuildingName));

    private static string Live(SceneWorld world, string layer)
    {
        var path = world.Project("invoicer", "invoicer", "invoicer-live", layer);
        world.LiveRun(path, "012");
        return path;
    }

    /// <summary>Waits for the block, then brings it into view (at 480 px the lane scrolls sideways and Building may be past the edge).</summary>
    private static void WaitForBlock(AppSession app, string prefix)
    {
        app.WaitUntil(() => app.BoundsOf(prefix, ControlType.Button) is not null, () => $"no live block named \"{prefix}…\"");
        var block = app.Window.FindAllDescendants(cf => cf.ByControlType(ControlType.Button))
            .FirstOrDefault(b => b.Properties.Name.ValueOrDefault?.StartsWith(prefix, StringComparison.Ordinal) == true);
        if (block is not null && block.Patterns.ScrollItem.IsSupported)
        {
            block.Patterns.ScrollItem.Pattern.ScrollIntoView();
            FlaUI.Core.Input.Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(100));
        }
    }
}

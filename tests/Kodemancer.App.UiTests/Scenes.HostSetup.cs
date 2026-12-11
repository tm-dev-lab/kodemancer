namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-11 (gap1/HostSetupCopy): a host-setup step. The Needs you row and its panel, then the step's own page with one command,
/// with several, and after Setup done when the check still fails (read from the state: nothing is run, nothing elevates, the
/// administrator terminal is a scene fake and Copy is never pressed, so the real clipboard is not touched).
/// </summary>
public sealed partial class Scenes
{
    private static Launch HostSetupWorld(SceneWorld world, string theme, string? over)
    {
        var layers = over is null
            ? new[] { "invoicer", "invoicer-host-setup" }
            : ["invoicer", "invoicer-host-setup", "invoicer-host-setup-" + over];
        return new Launch(theme, 1440, 900) { Path = world.Project("invoicer", layers) };
    }

    /// <summary>The Needs you page on the step: its row ("A step on your computer needs you") and the panel with "Set up your computer".</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void HostSetup_NeedsYouRow(string theme) =>
        Run("host-setup", "needs-you-row", new Launch(theme, 1440, 900), "needs-you:hostsetup", world => HostSetupWorld(world, theme, null),
            act: app => app.PressStartingWith("Needs you"), before: "board:content");

    /// <summary>The step's page: one command, several commands, or after a check that still fails (M3-35: commands and output folded).</summary>
    [Theory]
    [InlineData(null, "one-command", "host-setup:waiting", "dark")]
    [InlineData(null, "one-command", "host-setup:waiting", "light")]
    [InlineData("several", "several-commands", "host-setup:waiting", "dark")]
    [InlineData("several", "several-commands", "host-setup:waiting", "light")]
    [InlineData("failing", "still-failing", "host-setup:still-failing", "dark")]
    [InlineData("failing", "still-failing", "host-setup:still-failing", "light")]
    public void HostSetup_Page(string? over, string state, string scene, string theme) =>
        Run("host-setup", state, new Launch(theme, 1440, 900), scene, world => HostSetupWorld(world, theme, over),
            act: app =>
            {
                app.PressStartingWith("Needs you");
                app.WaitFor("needs-you:hostsetup");
                app.Press("Set up your computer");
            }, before: "board:content");
}

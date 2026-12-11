namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-15 (main/Settings, gap2/SettingsConnection): Settings on the open project. Every scene keeps keys in the app's memory,
/// the catalog offline and Tests canned (<c>--settings-scene</c>): no Credential Manager, no models.dev, no provider.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>main/Settings: AI services (Claude works, OpenAI needs its key), how features run, limits ("No limit"), Advanced.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Settings_Main(string theme) =>
        Run("settings", "main", new Launch(theme, 1440, 900), "settings", world => Settings(world, theme),
            app => app.Navigate("Settings"), before: "board:no-feature");

    /// <summary>gap2/SettingsConnection: "On this PC" added and tested (canned "ok"): the success line and Done.</summary>
    [Fact]
    public void Settings_AddConnected() =>
        Run("settings", "add-connected", Dark, "settings:add-connected", world => Settings(world, "dark"), app =>
        {
            AddLocalService(app);
        }, before: "board:no-feature");

    /// <summary>gap2/SettingsConnection (failure): the test could not reach the service; the problem in plain words, one action.</summary>
    [Fact]
    public void Settings_TestFailed() =>
        Run("settings", "test-failed", Dark, "settings:add-failed", world => Settings(world, "dark") with { SettingsScene = "unreachable" }, app =>
        {
            AddLocalService(app);
        }, before: "board:no-feature");

    /// <summary>Advanced › Which AI does what: the tiers table and the reviewer rule, Back to Settings.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Settings_Models(string theme) =>
        Run("settings", "models", new Launch(theme, 1440, 900), "settings:models", world => Settings(world, theme), app =>
        {
            app.Navigate("Settings");
            app.WaitFor("settings");
            app.Press("Which AI does what");
        }, before: "board:no-feature");

    /// <summary>Advanced › Commands: what runs without asking for this project, the add box, Back to Settings.</summary>
    [Fact]
    public void Settings_Commands() =>
        Run("settings", "commands", Dark, "settings:commands", world => Settings(world, "dark"), app =>
        {
            app.Navigate("Settings");
            app.WaitFor("settings");
            app.Press("Commands the AI may run without asking");
        }, before: "board:no-feature");

    /// <summary>Opens Settings, then adds "On this PC" (no key) and presses Connect.</summary>
    private static void AddLocalService(AppSession app)
    {
        app.Navigate("Settings");
        app.WaitFor("settings");
        app.Press("Add an AI service");
        app.WaitFor("settings:add-pick");
        app.Navigate("On this PC");
        app.WaitFor("settings:add-key");
        app.Press("Connect"); // the catalog lists Ollama's models (port 11434), so the test model is chosen, not asked
    }

    private static Launch Settings(SceneWorld world, string theme)
    {
        world.AiServices();
        return new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer"), SettingsScene = "ok" };
    }
}

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-10 (gap1/NeedsYou, ApprovalComposite, BlockedRetry, Escalations): what waits for the human. A command the simulated run
/// asks for waits under the lane (<c>--runs ask</c>: the model asks once, then holds; nothing runs), its composite form lists
/// its parts behind Show details, the stuck task of frame 5 has its panel under the lane, each escalation is on the Needs you
/// page, and the page itself with something waiting and with nothing.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>The approve-to-building world, with a run that asks for one command (or a line of two).</summary>
    private static Launch Asking(SceneWorld world, Launch launch, string runs)
    {
        world.BuildingAi();
        var path = world.Project("invoicer", "invoicer", "invoicer-planning");
        File.Delete(Path.Combine(path, ".kodemancer", "state", "011.json")); // nothing else in line: 015 is the one approved
        return launch with { Path = path, SpendCap = 15.00m, Planner = "hold", Runs = runs };
    }

    /// <summary>The run waits on the command and its panel is drawn under the lane (the capture never precedes the panel).</summary>
    private static void PanelDrawn(AppSession app)
    {
        app.WaitForReport("run", "waiting");
        app.WaitUntil(() => app.BoundsOf("Allow", FlaUI.Core.Definitions.ControlType.Button) is not null, () => "the command panel was never drawn");
    }

    private static void ApprovePlan(AppSession app)
    {
        app.Press("Open Monthly statement for each customer");
        app.WaitFor("conversation:plan");
        app.Press("Approve plan");
    }

    /// <summary>ApprovalComposite's main panel: "The AI wants to run a command", the command, Allow, Don't allow, More choices.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void NeedsYou_CommandUnderTheLane(string theme) =>
        Run("needs-you", "command", new Launch(theme, 1440, 900), "board:content", world => Asking(world, new Launch(theme, 1440, 900), "ask"),
            act: ApprovePlan, before: "board:no-feature", settle: PanelDrawn);

    /// <summary>ApprovalComposite's inset: a line of two commands, Show details open on its numbered parts.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void NeedsYou_CompositeParts(string theme) =>
        Run("needs-you", "composite", new Launch(theme, 1440, 900), "board:content", world => Asking(world, new Launch(theme, 1440, 900), "ask-composite"),
            act: ApprovePlan, before: "board:no-feature", settle: app =>
            {
                PanelDrawn(app);
                app.Press("Show details");
                app.WaitUntil(() => app.BoundsOf("npx tsx scripts/reset-test-db.ts", FlaUI.Core.Definitions.ControlType.Text) is not null,
                    () => "the parts were never listed");
            });

    /// <summary>The Needs you page on the waiting command: the row with "work is paused here", the panel with its breadcrumb.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void NeedsYou_PageWithACommand(string theme) =>
        Run("needs-you", "page-command", new Launch(theme, 1440, 900), "needs-you:command", world => Asking(world, new Launch(theme, 1440, 900), "ask"),
            act: app =>
            {
                ApprovePlan(app);
                PanelDrawn(app);
                app.PressStartingWith("Needs you");
            }, before: "board:no-feature");

    /// <summary>Frame 5 / BlockedRetry: the stuck task's panel under the lane (Try again with a note, Change the task).</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void NeedsYou_StuckUnderTheLane(string theme) =>
        Run("needs-you", "stuck", new Launch(theme, 1440, 900), "board:content",
            world => new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer", "invoicer-blocked"), SpendCap = 15.00m });

    /// <summary>BlockedRetry: "Try again with a note" opens the note card.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void NeedsYou_StuckNote(string theme) =>
        Run("needs-you", "stuck-note", new Launch(theme, 1440, 900), "board:content",
            world => new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer", "invoicer-blocked"), SpendCap = 15.00m },
            act: app => app.Press("Try again with a note"), settle: app => app.WaitUntil(
                () => app.BoundsOf(NoteLabel, FlaUI.Core.Definitions.ControlType.Edit) is not null, () => "the note card never opened"));

    private const string NoteLabel = "Your note for the next try";

    /// <summary>The Needs you page (gap1/NeedsYou) on frame 5's stuck task.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void NeedsYou_Page(string theme) =>
        Run("needs-you", "page", new Launch(theme, 1440, 900), "needs-you:stuck",
            world => new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer", "invoicer-blocked"), SpendCap = 15.00m },
            act: app => app.PressStartingWith("Needs you"), before: "board:content");

    /// <summary>
    /// The page with nothing waiting (S6): "Nothing needs you right now". The base project's planner questions for 013 are
    /// removed (they are listed on the page, so it would not be empty).
    /// </summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void NeedsYou_PageEmpty(string theme) =>
        Run("needs-you", "empty", new Launch(theme, 1440, 900), "needs-you:empty", world =>
        {
            var path = world.Project("invoicer", "invoicer");
            File.Delete(Path.Combine(path, ".kodemancer", "state", "013.planner.json"));
            return new Launch(theme, 1440, 900) { Path = path, SpendCap = 15.00m };
        }, act: app => app.PressStartingWith("Needs you"), before: "board:no-feature");

    /// <summary>Escalations A to D on the Needs you page: budget, a change outside the plan, a question, weakened checks.</summary>
    [Theory]
    [InlineData("invoicer-parked", "budget", "dark")]
    [InlineData("invoicer-parked", "budget", "light")]
    [InlineData("invoicer-needs-scope", "scope", "dark")]
    [InlineData("invoicer-needs-scope", "scope", "light")]
    [InlineData("invoicer-question", "question", "dark")]
    [InlineData("invoicer-question", "question", "light")]
    [InlineData("invoicer-weakened", "weakenedchecks", "dark")]
    [InlineData("invoicer-weakened", "weakenedchecks", "light")]
    public void NeedsYou_Escalation(string layer, string word, string theme) =>
        Run("needs-you", word, new Launch(theme, 1440, 900), "needs-you:" + word,
            world => new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer", layer) },
            act: app => app.PressStartingWith("Needs you"), before: "board:content");
}

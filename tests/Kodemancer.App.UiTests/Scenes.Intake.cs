using Kodemancer.Presentation.Intake;

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-23 (gap2/Intake, IntakeResult, IntakeEdges): the project analysis on the Board and its summary page. The analysis is
/// the scripted one (<c>--intake hold</c>, the screenshot default, or <c>none</c>): it reports its first steps and waits;
/// no model is called and nothing is spent.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>gap2/Intake A: a repository with code and no Kodemancer folder; the offer, priced, waits for the click.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_Offer(string theme) =>
        Run("intake", "offer", new Launch(theme, 1440, 900), "board:intake-offer", world =>
        {
            world.Connections(1);
            return new Launch(theme, 1440, 900) { Path = world.CheckedOut("ledgerly", "ledgerly") };
        });

    /// <summary>gap2/Intake A, no AI service: the price is unknown and Connect an AI service leads to Settings.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_NoService(string theme) =>
        Run("intake", "no-service", new Launch(theme, 1440, 900), "board:intake-no-service",
            world => new Launch(theme, 1440, 900) { Path = world.CheckedOut("ledgerly", "ledgerly"), Intake = ScriptedIntake.None });

    /// <summary>gap2/Intake B: the analysis under way, its steps, what is spent so far and Stop.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_Running(string theme) =>
        Run("intake", "running", new Launch(theme, 1440, 900), "board:intake-running", world =>
        {
            world.Connections(1);
            return new Launch(theme, 1440, 900) { Path = world.CheckedOut("ledgerly", "ledgerly") };
        }, app => app.Press(IntakeText.Analyze), before: "board:intake-offer");

    /// <summary>gap2/Intake B, stopped: what was read is kept and Analyze again goes on.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_Stopped(string theme) =>
        Run("intake", "stopped", new Launch(theme, 1440, 900), "board:intake-ended", world =>
        {
            world.Connections(1);
            return new Launch(theme, 1440, 900) { Path = world.CheckedOut("ledgerly", "ledgerly") };
        }, app =>
        {
            app.Press(IntakeText.Analyze);
            app.WaitFor("board:intake-running");
            app.Press(IntakeText.Stop);
        }, before: "board:intake-offer");

    /// <summary>gap2/IntakeEdges B: a monorepo too large to read at once (by file count), offered one top folder at a time.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_Large(string theme) =>
        Run("intake", "large", new Launch(theme, 1440, 900), "board:intake-large", world =>
        {
            world.Connections(1);
            return new Launch(theme, 1440, 900) { Path = world.LargeProject("platform") };
        });

    /// <summary>gap2/IntakeEdges C: a merge left half done; Kodemancer explains it and never fixes Git on its own.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_GitMergeInProgress(string theme) =>
        Run("intake", "git-merge", new Launch(theme, 1440, 900), "board:intake-git-merge_in_progress", world =>
        {
            world.Connections(1);
            var path = world.CheckedOut("ledgerly", "ledgerly");
            File.WriteAllText(Path.Combine(path, ".git", "MERGE_HEAD"), new string('0', 40) + "\n");
            return new Launch(theme, 1440, 900) { Path = path };
        });

    /// <summary>gap2/IntakeEdges A: a project delivered with Kodemancer, cloned elsewhere: its features rebuilt from Git.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_Rebuilt(string theme) =>
        Run("intake", "rebuilt", new Launch(theme, 1440, 900), "board:intake-rebuilt", world =>
        {
            world.Connections(1);
            return new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer-clone") };
        });

    /// <summary>gap2/IntakeResult: the summary waiting to be checked; the Board card leads to it.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_Result(string theme) =>
        Run("intake", "result", new Launch(theme, 1440, 900), "profile:review", world =>
        {
            world.Connections(1);
            return new Launch(theme, 1440, 900) { Path = world.CheckedOut("ledgerly", "ledgerly", "ledgerly-profile") };
        }, app => app.Press(IntakeText.OpenSummary), before: "board:intake-review");

    /// <summary>gap2/IntakeResult, details open: the full file and the other AI tools' notes it was read with.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_ResultDetails(string theme) =>
        Run("intake", "result-details", new Launch(theme, 1440, 900), "profile:review", world =>
        {
            world.Connections(1);
            return new Launch(theme, 1440, 900) { Path = world.CheckedOut("ledgerly", "ledgerly", "ledgerly-profile") };
        }, app =>
        {
            app.Press(IntakeText.OpenSummary);
            app.WaitFor("profile:review");
            app.Press(ProfileText.Details);
        }, before: "board:intake-review", settle: app => Shown(app, "---")); // the raw file starts with its front matter

    /// <summary>gap2/IntakeResult, Ask for changes: the summary is changed only through the conversation (Q4).</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_AskForChanges(string theme) =>
        Run("intake", "ask-for-changes", new Launch(theme, 1440, 900), "profile:chat", world =>
        {
            world.Connections(1);
            return new Launch(theme, 1440, 900) { Path = world.CheckedOut("ledgerly", "ledgerly", "ledgerly-profile") };
        }, app =>
        {
            app.Press(IntakeText.OpenSummary);
            app.WaitFor("profile:review");
            app.Press(ProfileText.AskForChanges);
        }, before: "board:intake-review");

    /// <summary>gap2/Intake A with Show details open and gap2/IntakeEdges D: the model, the files, and the other AI tools' notes.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Intake_OfferDetails(string theme) =>
        Run("intake", "offer-details", new Launch(theme, 1440, 900), "board:intake-offer", world =>
        {
            world.Connections(1);
            return new Launch(theme, 1440, 900) { Path = world.CheckedOut("ledgerly", "ledgerly") };
        }, app => app.Press(IntakeText.OfferDetails), settle: app => Shown(app, IntakeText.NotesBody[..20]));

    /// <summary>A details box opened by a press: the scene word does not change, so wait for its text on screen.</summary>
    private static void Shown(AppSession app, string prefix) =>
        app.WaitUntil(() => app.BoundsOf(prefix, FlaUI.Core.Definitions.ControlType.Text) is { Height: > 0 }, () => $"details not shown: {prefix}");
}

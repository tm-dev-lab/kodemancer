namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-22d (gap4, the owner's first real run): the Ready cards with their number, order and proof; the "Decided alone" flyout; a
/// feature that stopped on its own keeping its lane; the stuck panel with the real failure line; the plan's "Other: write your own
/// answer"; and the navigation pane open over the page in a narrow window.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>gap4/BoardReadyCards (dark and light): every card but a delivered one is full, with its number, order and proof.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Board_ReadyCards(string theme) =>
        Run("board", "ready-cards", new Launch(theme, 1440, 900), "board:content",
            world => new Launch(theme, 1440, 900) { Path = Running(world), SpendCap = 15.00m },
            settle: app => app.WaitForReport("board", "T03:Building"));

    /// <summary>gap4/DecidedAlone: the card's "Decided alone · 2" link opens the flyout of what was decided (Esc or × closes it).</summary>
    [Fact]
    public void Board_DecidedAloneFlyout() =>
        Run("board", "decided-alone-open", Dark, "board:content",
            world => Dark with { Path = world.Project("invoicer", "invoicer", "invoicer-decided-alone"), SpendCap = 15.00m },
            act: app =>
            {
                app.WaitForReport("mode", "autonomous");
                app.Press("Decided alone 2 times: show what was decided");
            },
            settle: app => app.WaitUntil(() => app.BoundsOf("Nothing here needs you.", FlaUI.Core.Definitions.ControlType.Text) is not null,
                () => "the Decided alone flyout never opened"));

    /// <summary>
    /// gap4/BoardStopped: Export invoices as CSV stopped on its own (task 3 still stuck after its rewrite) and nothing else runs, so
    /// its lane stays, read-only, with "See what's stuck" the one primary; the title bar reads "Stopped · needs you".
    /// </summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Board_StoppedOnItsOwn(string theme) =>
        Run("board", "stopped", new Launch(theme, 1440, 900), "board:content",
            world => new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer", "invoicer-stopped") },
            settle: app => app.WaitUntil(() => app.BoundsOf("Stopped · needs you") is not null, () => "the chip never read Stopped · needs you"));

    /// <summary>gap4/StuckPanel: "See what's stuck" opens Needs you on the item: the reason, what the AI said, the question, the failure line.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void NeedsYou_StuckAfterRewrite(string theme) =>
        Run("needs-you", "stuck-after-rewrite", new Launch(theme, 1440, 900), "needs-you:stuck",
            world => new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer", "invoicer-stopped") },
            act: app => app.PressStartingWith("See what's stuck"), before: "board:content",
            settle: app => app.WaitUntil(() => app.BoundsOf("Open the log", FlaUI.Core.Definitions.ControlType.Button) is not null,
                () => "the stuck panel never showed Open the log"));

    /// <summary>The plan's questions: "Other: write your own answer" opens its focused box, and the note box goes.</summary>
    [Fact]
    public void Conversation_OwnAnswer() =>
        Run("conversation", "own-answer", Dark, "conversation:questions", world => Planning(world, "dark"),
            act: app =>
            {
                app.Press("Open Multi-currency totals");
                app.WaitFor("conversation:questions");
                app.Choose("Other: write your own answer");
            }, before: "board:no-feature",
            settle: app => app.WaitUntil(() => app.BoundsOf("Your own answer", FlaUI.Core.Definitions.ControlType.Edit) is not null,
                () => "the own-answer box never opened"));

    /// <summary>gap4/SidebarOverlay: below 1280 px the open pane lies over the page with its own surface, border and shadow.</summary>
    [Fact]
    public void Shell_NavigationOverlay_At1024() =>
        Run("shell", "nav-overlay", new Launch("dark", 1024, 640), "board:content",
            world => new Launch("dark", 1024, 640) { Path = Running(world), SpendCap = 15.00m },
            act: app => app.Press("Open navigation"),
            settle: app => app.WaitUntil(() => app.BoundsOf("Close navigation", FlaUI.Core.Definitions.ControlType.Button) is not null,
                () => "the pane never opened over the page"));
}

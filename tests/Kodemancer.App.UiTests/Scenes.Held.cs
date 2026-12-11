namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-33 (gap3/HeldPlanFix): a feature on hold. Frame 1 the Delivery page (dark and light), 2 the Final check still not met,
/// 3 Plan the fix on the Conversation page with the proposal read from the fixture (no model is called), 4 the held item in
/// Needs you, 5 the final check that could not run. Every frame dark; frame 1 light too.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>Frame 1: the goal and what the reviewer saw, Plan the fix and Open the report; no command, no folder.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Held_Delivery(string theme) =>
        Run("held-plan-fix", "1", new Launch(theme, 1440, 900), "delivery:held", world => Finish(world, theme, "invoicer-final-failed"),
            OpenDelivery, before: "board:no-feature");

    /// <summary>Frame 2: the Final check still not met, the held panel in place of the outcome card.</summary>
    [Fact]
    public void Held_FinalCheck() =>
        Run("held-plan-fix", "2", new Launch("dark", 1440, 900), "final-check:still-not-met", world => Finish(world, "dark", "invoicer-final-failed"),
            app =>
            {
                OpenDelivery(app);
                app.WaitFor("delivery:held");
                app.Press("See the final check");
            }, before: "board:no-feature");

    /// <summary>Frame 3: Plan the fix: the context card, the explanation, the proposed fix with no estimate; the chip "Planning a fix".</summary>
    [Fact]
    public void Held_PlanTheFix() =>
        Run("held-plan-fix", "3", new Launch("dark", 1440, 900), "conversation:fix-proposed",
            world => Finish(world, "dark", "invoicer-final-failed", "invoicer-held-fix"), app =>
            {
                OpenDelivery(app);
                app.WaitFor("delivery:held");
                app.Press("Plan the fix");
            }, before: "board:no-feature");

    /// <summary>Frame 4: the held item in Needs you: "A goal was not met · Export invoices as CSV", Plan the fix.</summary>
    [Fact]
    public void Held_NeedsYou() =>
        Run("held-plan-fix", "4", new Launch("dark", 1440, 900), "needs-you:held", world => Finish(world, "dark", "invoicer-final-failed"),
            app => app.PressStartingWith("Needs you"), before: "board:no-feature");

    /// <summary>Frame 5: the final check could not run: Check again and "Use another AI service"; no Plan the fix.</summary>
    [Fact]
    public void Held_NotRun() =>
        Run("held-plan-fix", "5", new Launch("dark", 1440, 900), "delivery:held", world => Finish(world, "dark", "invoicer-final-not-run"),
            OpenDelivery, before: "board:no-feature");
}

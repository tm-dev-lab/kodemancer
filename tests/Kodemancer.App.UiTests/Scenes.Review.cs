namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-12 (main/Review, gap2/StatesA): the Review page on the invoicer project. T03 was delivered on its second try with its
/// receipt in the integration commit; in the approved layer T04 is tested and approved, being added (Guided), with one file the
/// person allowed (M3-34). M3-37: frame 3's Supervised bar and its note left v1 with Supervised, and their scenes with them.
/// No run, no model: the page reads Git and the state files only.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>main/Review as the owner chose it ("Simple first frames"): the verdict and the proof, the diff one click away.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Review_Delivered(string theme) =>
        Run("review", "delivered", new Launch(theme, 1440, 900), "review:content", world => Review(world, theme), OpenReview, before: "board:content");

    /// <summary>main/Review with the changes open (one column), to compare with the frame as drawn.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Review_Changes(string theme) =>
        Run("review", "changes", new Launch(theme, 1440, 900), "review:changes", world => Review(world, theme), app =>
        {
            OpenReview(app);
            app.WaitFor("review:content");
            app.Press("Show the changes");
        }, before: "board:content");

    [Fact]
    public void Review_SideBySide() =>
        Run("review", "side-by-side", Dark, "review:side-by-side", world => Review(world, "dark"), app =>
        {
            OpenReview(app);
            app.WaitFor("review:content");
            app.Press("Show the changes");
            app.WaitFor("review:changes");
            app.Press("Side by side");
        }, before: "board:content");

    /// <summary>T04 tested and approved, being added to the feature (Guided), opened from its card on the Board.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Review_Approved(string theme) =>
        Run("review", "approved", new Launch(theme, 1440, 900), "review:content", world => Review(world, theme, "invoicer-review-approved"),
            OpenT04, before: "board:content");

    /// <summary>M3-34: T04's changes, with "Allowed by you" on the file the person allowed (web/src/strings.ts).</summary>
    [Fact]
    public void Review_AllowedByYou() =>
        Run("review", "allowed-by-you", Dark, "review:changes", world => Review(world, "dark", "invoicer-review-approved"), app =>
        {
            OpenT04(app);
            app.WaitFor("review:content");
            app.Press("Show the changes");
        }, before: "board:content");

    /// <summary>gap2/StatesA, empty: nothing finished yet on this project.</summary>
    [Fact]
    public void Review_Empty() =>
        Run("review", "empty", Dark, "review:empty", world => Dark with { Path = world.Project("invoicer", "invoicer") }, OpenReview, before: "board:no-feature");

    private static void OpenReview(AppSession app) => app.Navigate("Review");

    /// <summary>T04's card on the Board (a card with a review is a button to UI Automation; its name starts with the title).</summary>
    private static void OpenT04(AppSession app) => app.PressStartingWith("Add an Export button to the invoice list");

    private static Launch Review(SceneWorld world, string theme, params string[] more) =>
        new Launch(theme, 1440, 900) { Path = world.Project("invoicer", ["invoicer", "invoicer-review", .. more]), SpendCap = 15.00m };
}

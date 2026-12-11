namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-12 (main/Review, frame 3's Supervised bar, gap2/StatesA): the Review page on the invoicer project. T03 was delivered on
/// its second try with its receipt in the integration commit; in the Supervised layer T04 waits for the person's acceptance.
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

    /// <summary>Frame 3, Supervised: tested and approved, waiting for the person: Accept and deliver, or Retry with a note.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Review_Supervised(string theme) =>
        Run("review", "supervised", new Launch(theme, 1440, 900), "review:supervised", world => Review(world, theme, "invoicer-review-supervised"),
            OpenReview, before: "board:content");

    /// <summary>gap1/BlockedRetry's note, on the Review page: "Your note for the next try".</summary>
    [Fact]
    public void Review_Note() =>
        Run("review", "note", Dark, "review:note", world => Review(world, "dark", "invoicer-review-supervised"), app =>
        {
            OpenReview(app);
            app.WaitFor("review:supervised");
            app.Press("Retry with a note");
        }, before: "board:content");

    /// <summary>gap2/StatesA, empty: nothing finished yet on this project.</summary>
    [Fact]
    public void Review_Empty() =>
        Run("review", "empty", Dark, "review:empty", world => Dark with { Path = world.Project("invoicer", "invoicer") }, OpenReview, before: "board:no-feature");

    private static void OpenReview(AppSession app) => app.Navigate("Review");

    private static Launch Review(SceneWorld world, string theme, params string[] more) =>
        new Launch(theme, 1440, 900) { Path = world.Project("invoicer", ["invoicer", "invoicer-review", .. more]), SpendCap = 15.00m };
}

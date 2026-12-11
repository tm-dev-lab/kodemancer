namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-09: live cost. A model call logged mid-run (a line appended to <c>012.spend.jsonl</c>, as the runner writes it) reaches
/// the title-bar chip, the lane's spend and T03's card through the real file watcher; tokens per model and an unreadable line
/// sit behind Show details; a model with no price is said plainly on the lane.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>One more call on T03 ($0.48): $4.68 becomes $5.16 on the chip and the lane, T03's card $1.52 becomes $2.00.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void LiveCost_MidRun_ChipAndLaneFollowAModelCall(string theme)
    {
        var project = string.Empty;
        Run("cost", "mid-run", new Launch(theme, 1440, 900), "board:content", world =>
        {
            project = world.Project("invoicer", "invoicer", "invoicer-live", "invoicer-live-cost");
            world.LiveRun(project, "012");
            return new Launch(theme, 1440, 900) { Path = project, SpendCap = 15.00m };
        }, act: app =>
        {
            app.WaitForReport("board", "T03:Building");
            app.WaitUntil(() => app.BoundsOf("Spent $4.68", FlaUI.Core.Definitions.ControlType.Text) is not null,
                () => "the lane never read $4.68 before the call");
            File.AppendAllText(SpendFile(project), CallLine);
        }, settle: app =>
        {
            app.WaitUntil(() => app.BoundsOf("Spent $5.16", FlaUI.Core.Definitions.ControlType.Text) is not null,
                () => "the lane's spend never followed the call");
            // The chip and T03's card are drawn from the same read as the lane (one Show): the capture shows $5.16 and $2.00.
        });
    }

    /// <summary>Show details on the lane: tokens per model, the unreadable line, and the no-price sentence (always shown).</summary>
    [Fact]
    public void LiveCost_TokensPerModel_BehindDetails() =>
        Run("cost", "details", Dark, "board:content", world =>
        {
            var project = world.Project("invoicer", "invoicer", "invoicer-live", "invoicer-live-cost");
            world.LiveRun(project, "012");
            return Dark with { Path = project, SpendCap = 15.00m };
        }, act: app =>
        {
            app.WaitForReport("board", "T03:Building");
            app.WaitUntil(() => app.BoundsOf("One AI model has no price list") is not null,
                () => "the no-price sentence is not on the lane"); // M3-35: one plain line; the model is in the details
            app.Press("Show spend details");
        }, settle: app =>
        {
            app.WaitUntil(() => app.BoundsOf("gpt-5 742k") is not null, () => "tokens per model never showed");
            app.WaitUntil(() => app.BoundsOf("1 line of the spending record could not be read") is not null, () => "the skipped line is not said");
            app.WaitUntil(() => app.BoundsOf("No price found for qwen3-coder on local") is not null, () => "the model with no price is not in the details");
        });

    /// <summary>
    /// M3-16 review: the opened details at 1024 px. The block has its own row under the lane's header, so the progress row keeps
    /// its width: the block starts below the progress text, and the progress text is one line.
    /// </summary>
    [Fact]
    public void LiveCost_DetailsOpen_At1024() =>
        Run("cost", "details", new Launch("dark", 1024, 640), "board:content", world =>
        {
            var project = world.Project("invoicer", "invoicer", "invoicer-live", "invoicer-live-cost");
            world.LiveRun(project, "012");
            return new Launch("dark", 1024, 640) { Path = project, SpendCap = 15.00m };
        }, act: app =>
        {
            app.WaitForReport("board", "T03:Building");
            app.Press("Show spend details");
        }, settle: app =>
        {
            System.Drawing.Rectangle? progress = null, block = null;
            app.WaitUntil(() =>
            {
                progress = app.Window.FindFirstDescendant(cf => cf.ByAutomationId("ProgressLive"))?.BoundingRectangle;
                block = app.BoundsOf(Kodemancer.Presentation.Shell.SpendText.TokensPerModel, FlaUI.Core.Definitions.ControlType.Text);
                return progress is not null && block is not null;
            }, () => "the progress text or the opened details are not on the lane");
            Assert.True(block!.Value.Top >= progress!.Value.Bottom, $"the details ({block}) start beside the progress row ({progress}), not under it");
            Assert.True(progress.Value.Height < 28, $"the progress text wrapped ({progress})");
        });

    /// <summary>The model call a run appends: T03's executor on gpt-5, $0.48.</summary>
    private const string CallLine =
        "{\"timestamp\":\"2026-12-10T14:05:00+00:00\",\"spec\":\"012\",\"task\":\"T03\",\"role\":\"executor\",\"connection\":\"openai\","
        + "\"model\":\"gpt-5\",\"input_tokens\":30000,\"output_tokens\":2000,\"usd\":0.48}\n";

    private static string SpendFile(string project) => Path.Combine(project, ".kodemancer", "state", "012.spend.jsonl");
}

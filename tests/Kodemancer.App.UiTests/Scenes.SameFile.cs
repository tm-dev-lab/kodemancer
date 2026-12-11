using Kodemancer.Testing.Repos;

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-39 (gap3/SameFile 1-7): you and the AI changed the same file. The invoicer's finished feature 012 with the question saved
/// as the engine saves it (<see cref="SameFileScene"/>: real commits, the person's README in the working folder). No run, no
/// model: frame 1 (dark and light) the question, 2 the differences, 3 three files, 4 a choice per file, 5 the answer being
/// applied (a run holds the feature), 6 delivered with Restore, 7 Needs you while the feature runs Autonomous.
/// </summary>
public sealed partial class Scenes
{
    private static Launch SameFile(SameFileWorldArgs args)
    {
        var launch = Finish(args.World, args.Theme, ["invoicer-final-met", .. args.Layers ?? []]);
        SameFileScene.Ask(launch.Path!, "012", args.Files, args.Moment);
        if (args.Moment == SameFileScene.Moment.Applying)
            args.World.LiveRun(launch.Path!, "012"); // the answer's run holds the feature
        return launch;
    }

    private sealed record SameFileWorldArgs(SceneWorld World, string Theme, IReadOnlyList<string>? Files = null,
        SameFileScene.Moment Moment = SameFileScene.Moment.Asked, string[]? Layers = null);

    /// <summary>Frame 1: "You changed README.md while I was working, and I changed it too." Join both recommended.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void SameFile_Question(string theme) =>
        Run("same-file", "1", new Launch(theme, 1440, 900), "delivery:same-file", world => SameFile(new(world, theme)), OpenDelivery, before: "board:no-feature");

    /// <summary>Frame 2: "See the differences": each side's change with its added lines, and what Join both keeps.</summary>
    [Fact]
    public void SameFile_Differences() =>
        Run("same-file", "2", new Launch("dark", 1440, 900), "delivery:same-file-differences", world => SameFile(new(world, "dark")), app =>
        {
            OpenDelivery(app);
            app.WaitFor("delivery:same-file");
            app.Press("See the differences");
        }, before: "board:no-feature");

    /// <summary>Frame 3: three files, one choice for all, "Show details · choose for each file".</summary>
    [Fact]
    public void SameFile_ThreeFiles() =>
        Run("same-file", "3", new Launch("dark", 1440, 900), "delivery:same-file", world => SameFile(new(world, "dark", SameFileScene.ThreeFiles)),
            OpenDelivery, before: "board:no-feature");

    /// <summary>Frame 4: a choice per file, "Use these choices", "Then I check every goal again."</summary>
    [Fact]
    public void SameFile_PerFile() =>
        Run("same-file", "4", new Launch("dark", 1440, 900), "delivery:same-file-per-file", world => SameFile(new(world, "dark", SameFileScene.ThreeFiles)), app =>
        {
            OpenDelivery(app);
            app.WaitFor("delivery:same-file");
            app.Press("Show details · choose for each file");
        }, before: "board:no-feature");

    /// <summary>Frame 5: "Joining your change with mine… then checking every goal again", the backup saved, the join under way.</summary>
    [Fact]
    public void SameFile_Applying() =>
        Run("same-file", "5", new Launch("dark", 1440, 900), "delivery:same-file-applying",
            world => SameFile(new(world, "dark", Moment: SameFileScene.Moment.Applying)), OpenDelivery, before: "board:no-feature");

    /// <summary>Frame 6: in your project, Proven; "Your version of README.md is saved in a backup — Restore".</summary>
    [Fact]
    public void SameFile_Delivered() =>
        Run("same-file", "6", new Launch("dark", 1440, 900), "delivery:delivered",
            world => SameFile(new(world, "dark", Moment: SameFileScene.Moment.Delivered)), OpenDelivery, before: "board:no-feature");

    /// <summary>Frame 7: Needs you while the feature runs Autonomous: "Autonomous never chooses this for you, because it is your work."</summary>
    [Fact]
    public void SameFile_NeedsYouAutonomous() =>
        Run("same-file", "7", new Launch("dark", 1440, 900), "needs-you:samefile",
            world => SameFile(new(world, "dark", Layers: ["invoicer-autonomous"])), app => app.PressStartingWith("Needs you"), before: "board:no-feature");
}

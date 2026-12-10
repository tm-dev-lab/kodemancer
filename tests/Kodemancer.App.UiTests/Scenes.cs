using System.Text.Json;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-05 scene runner: each scene starts the real app on fixture repositories (M3-04 layers), waits for the scene the
/// app reports, captures the client area to <c>screens/&lt;screen&gt;-&lt;state&gt;-&lt;theme&gt;-&lt;size&gt;.png</c>, and only
/// then asserts: the client size, a non-blank capture, and a name on every focusable element. Scenes are independent:
/// own data folder, own projects, own app process.
/// </summary>
public sealed class Scenes
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse(AppSession.Now, System.Globalization.CultureInfo.InvariantCulture);

    private static readonly Launch Dark = new("dark", 1440, 900);
    private static readonly Launch Light = new("light", 1440, 900);

    private static string ScreensDir => Environment.GetEnvironmentVariable("KODEMANCER_SCREENS") is { Length: > 0 } dir
        ? dir
        : Path.Combine(Path.GetTempPath(), "kodemancer-screens");

    [Theory]
    [InlineData("dark", 1440, 900)]
    [InlineData("light", 1440, 900)]
    [InlineData("dark", 1024, 640)]
    [InlineData("dark", 1880, 1000)]
    public void Start_FirstRun(string theme, int width, int height) => Run("start", "first-run", new Launch(theme, width, height), "start");

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Start_RecentProjects(string theme) =>
        Run("start", "recent", new Launch(theme, 1440, 900), "start", world =>
        {
            world.Connections(3);
            world.Recent(@"D:\work\docs-site", Now.AddDays(-30));
            world.Recent(world.Project("billing-api", "invoicer"), Now.AddDays(-2));
            world.Recent(world.Project("invoicer", "invoicer", "invoicer-live"), Now.AddMinutes(-3));
            return new Launch(theme, 1440, 900);
        });

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Start_NotAGitRepository(string theme) =>
        Run("start", "not-git", new Launch(theme, 1440, 900), "start:not-git", world =>
        {
            world.Connections(3);
            world.Recent(world.Project("invoicer", "invoicer", "invoicer-live"), Now.AddMinutes(-3));
            return new Launch(theme, 1440, 900) { Path = world.Folder("notes") };
        });

    [Fact]
    public void CreateGit_Confirmation()
    {
        Run("create-git", "confirm", Dark, "start:create-git", world => Dark with { Path = world.Folder("notes") },
            app => app.Press("Create Git repository here…"), before: "start:not-git");
    }

    [Fact]
    public void CreateGit_IdentityMissing()
    {
        var notes = string.Empty;
        Run("create-git", "identity-missing", Dark, "start:identity-missing", world =>
        {
            world.Identity(set: false);
            notes = world.Folder("notes");
            return Dark with { Path = notes };
        }, app =>
        {
            app.Press("Create Git repository here…");
            app.WaitFor("start:create-git");
            app.Press("Create repository");
        }, before: "start:not-git", check: _ => Assert.False(Directory.Exists(Path.Combine(notes, ".git")), "nothing is created without an identity"));
    }

    [Fact]
    public void CreateGit_Created_OpensTheNewProject()
    {
        Run("create-git", "created", Dark, "board:new-project", world => Dark with { Path = world.Folder("notes") }, app =>
        {
            app.Press("Create Git repository here…");
            app.WaitFor("start:create-git");
            app.Press("Create repository");
        }, before: "start:not-git");
    }

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Board_NewProject(string theme) =>
        Run("board", "new-project", new Launch(theme, 1440, 900), "board:new-project", world =>
        {
            var path = world.Project("invoicer", "invoicer");
            Directory.Delete(Path.Combine(path, ".kodemancer"), recursive: true);
            return new Launch(theme, 1440, 900) { Path = path };
        });

    [Fact]
    public void Board_Loading() =>
        Run("board", "loading", Dark, "board:loading", world => Dark with { Path = world.Project("invoicer", "invoicer", "invoicer-live"), HoldLoading = true });

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Board_DamagedState(string theme) =>
        Run("board", "state-damaged", new Launch(theme, 1440, 900), "board:error",
            world => new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer", "invoicer-damaged") });

    /// <summary>1024 x 640 is below the 1280 px threshold: the navigation is the 48 px rail (S9).</summary>
    [Theory]
    [InlineData(1440, 900)]
    [InlineData(1024, 640)]
    public void Board_Live(int width, int height) =>
        Run("board", "live", new Launch("dark", width, height), "board:content",
            world => new Launch("dark", width, height) { Path = world.Project("invoicer", "invoicer", "invoicer-live"), SpendCap = 15.00m });

    [Fact]
    public void Board_Blocked() =>
        Run("board", "blocked", Light, "board:content", world => Light with { Path = world.Project("invoicer", "invoicer", "invoicer-blocked"), SpendCap = 15.00m });

    /// <summary>One scene: world, launch, optional steps, wait, capture, then the checks.</summary>
    private static void Run(string screen, string state, Launch launch, string scene, Func<SceneWorld, Launch>? arrange = null,
        Action<AppSession>? act = null, string? before = null, Action<SceneWorld>? check = null)
    {
        var name = $"{screen}-{state}-{launch.Theme}-{launch.Size}";
        using var world = new SceneWorld(name);
        var actual = arrange?.Invoke(world) ?? launch;
        using var app = AppSession.Start(actual, world.DataDir);
        if (act is not null)
        {
            app.WaitFor(before ?? scene);
            act(app);
        }
        var report = app.WaitFor(scene);
        var file = Path.Combine(ScreensDir, name + ".png");
        var captured = WindowImages.CaptureClient(app.Handle, file);
        File.WriteAllText(Path.Combine(ScreensDir, name + ".json"), report.ToString());
        var unnamed = app.UnnamedFocusable();

        Assert.True(captured.Printed, $"{name}: PrintWindow failed");
        Assert.Equal((launch.Width, launch.Height), Expected(report, captured));
        Assert.False(WindowImages.IsBlank(file), $"{name}: the capture is one flat colour");
        Assert.Equal(launch.Theme == "light" ? "Light" : "Dark", report.GetProperty("actualTheme").GetString());
        Assert.Equal("solid-screenshot", report.GetProperty("backdrop").GetString());
        Assert.True(unnamed.Count == 0, $"{name}: focusable elements without a name: {string.Join("; ", unnamed)}");
        check?.Invoke(world);
    }

    /// <summary>The capture's size in device-independent pixels (the runner is at 96 DPI; a scaled display divides).</summary>
    private static (int, int) Expected(JsonElement report, (int Width, int Height, bool Printed) captured)
    {
        var scale = report.GetProperty("dpi").GetUInt32() / 96.0;
        return ((int)Math.Round(captured.Width / scale), (int)Math.Round(captured.Height / scale));
    }
}

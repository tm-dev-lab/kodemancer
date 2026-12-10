using System.Text.Json;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-05 scene runner: each scene starts the real app on fixture repositories (M3-04 layers), waits for the scene the
/// app reports, captures the client area to <c>screens/&lt;screen&gt;-&lt;state&gt;-&lt;theme&gt;-&lt;size&gt;.png</c>, and only
/// then asserts: the client size, a non-blank capture, and a name on every focusable element. Scenes are independent:
/// own data folder, own projects, own app process.
/// </summary>
public sealed partial class Scenes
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
            world.Recent(Running(world), Now.AddMinutes(-3));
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
            world => new Launch("dark", width, height) { Path = Running(world), SpendCap = 15.00m },
            settle: app => app.WaitForReport("board", "T03:Building"));

    [Fact]
    public void Board_Blocked() =>
        Run("board", "blocked", Light, "board:content", world => Light with { Path = world.Project("invoicer", "invoicer", "invoicer-blocked"), SpendCap = 15.00m });

    /// <summary>S6: no feature is running; the in-line list and the ideas still show.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Board_NoFeature(string theme) =>
        Run("board", "no-feature", new Launch(theme, 1440, 900), "board:no-feature",
            world => new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer"), SpendCap = 15.00m });

    /// <summary>
    /// The live board (M3-06): the state file changes on disk the way a CLI run saves it (T03 goes to review, PROVING),
    /// the file watcher reloads, and the same card now stands under Testing. Waits are bounded on the report's lane
    /// digest, then on the card's place (polled through UIA); the capture is taken after the move.
    /// </summary>
    [Fact]
    public void Board_LiveUpdate_MovesTheCardToTesting()
    {
        var project = string.Empty;
        Run("board", "live-update", Dark, "board:content", world =>
        {
            project = Running(world);
            return Dark with { Path = project, SpendCap = 15.00m };
        }, act: app =>
        {
            app.WaitForReport("board", "T03:Building");
            SceneWorld.Replace(project, "invoicer-live-proving", Path.Combine(".kodemancer", "state", "012.json"));
        }, settle: app =>
        {
            app.WaitForReport("board", "T03:Testing");
            // The report can be written before the lane's layout (and, outside screenshot mode, its slide) has settled:
            // look again, bounded, until the card stands under Testing.
            var seen = "not found yet";
            app.WaitUntil(() =>
            {
                var card = app.BoundsOf(T03 + " · Testing");
                var testing = app.BoundsOf("Testing", FlaUI.Core.Definitions.ControlType.Text);
                var reviewing = app.BoundsOf("Reviewing", FlaUI.Core.Definitions.ControlType.Text);
                if (card is not { } c || testing is not { } t || reviewing is not { } r)
                    return false;
                var centre = c.Left + c.Width / 2;
                seen = $"centre {centre}, Testing {t.Left}..{r.Left}";
                return centre >= t.Left && centre < r.Left;
            }, () => $"the card never stood under Testing ({seen})");
        });
    }

    /// <summary>
    /// M3-24 (gap2/AutonomousConsent): Autonomous on the lane's switch opens the consent dialog over the dimmed live board,
    /// the lane's header left lit; nothing is recorded yet.
    /// </summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Autonomous_Consent(string theme)
    {
        var project = string.Empty;
        Run("autonomous", "consent", new Launch(theme, 1440, 900), "board:autonomous-consent", world =>
        {
            project = Running(world);
            return new Launch(theme, 1440, 900) { Path = project, SpendCap = 15.00m };
        }, act: app => app.Press("Autonomous"), before: "board:content",
            check: _ => Assert.False(File.Exists(ConsentFile(project)), "opening the dialog records nothing"));
    }

    /// <summary>
    /// M3-24: "Turn on Autonomous" writes the feature's consent to <c>state/project.autonomy.json</c> with the scene's Git
    /// name and the limit, closes the dialog, and the switch then reads Autonomous (the report's mode and the button's
    /// UIA ItemStatus).
    /// </summary>
    [Fact]
    public void Autonomous_Accept_WritesTheConsentAndTheSwitchReadsAutonomous()
    {
        var project = string.Empty;
        Run("autonomous", "accepted", Dark, "board:content", world =>
        {
            project = Running(world);
            return Dark with { Path = project, SpendCap = 15.00m };
        }, act: app =>
        {
            app.Press("Autonomous");
            app.WaitFor("board:autonomous-consent");
            app.Press("Turn on Autonomous");
        }, settle: app =>
        {
            app.WaitForReport("mode", "autonomous");
            app.WaitUntil(() => app.ItemStatus("Autonomous") == "Selected" && app.ItemStatus("Guided") == string.Empty,
                () => $"the switch reads Autonomous \"{app.ItemStatus("Autonomous")}\", Guided \"{app.ItemStatus("Guided")}\"");
        }, check: _ =>
        {
            var file = ConsentFile(project);
            Assert.True(File.Exists(file), "accepting writes the consent file");
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            var consent = Assert.Single(doc.RootElement.GetProperty("consents").EnumerateArray());
            Assert.Equal(("feature", "012", "Kodemancer Test", 15.00m), (consent.GetProperty("scope").GetString(), consent.GetProperty("spec_id").GetString(),
                consent.GetProperty("accepted_by").GetString(), consent.GetProperty("spend_limit_usd").GetDecimal()));
        });
    }

    /// <summary>M3-24: the "Decided alone · N" chips (gap2/AutonomousConsent inset) on a feature that runs Autonomous.</summary>
    [Fact]
    public void Board_DecidedAlone() =>
        Run("board", "decided-alone", Dark, "board:content",
            world => Dark with { Path = world.Project("invoicer", "invoicer", "invoicer-decided-alone"), SpendCap = 15.00m },
            settle: app => app.WaitForReport("mode", "autonomous"));

    private static string ConsentFile(string project) => Path.Combine(project, ".kodemancer", "state", "project.autonomy.json");

    private const string T03 = "Stream large exports in pages of 1,000";

    /// <summary>The live fixture with its run lock held by a live process (this test host), so the board reads as running.</summary>
    private static string Running(SceneWorld world)
    {
        var path = world.Project("invoicer", "invoicer", "invoicer-live");
        world.LiveRun(path, "012");
        return path;
    }

    /// <summary>One scene: world, launch, optional steps, wait, capture, then the steps after it and the checks.</summary>
    private static void Run(string screen, string state, Launch launch, string scene, Func<SceneWorld, Launch>? arrange = null,
        Action<AppSession>? act = null, string? before = null, Action<SceneWorld>? check = null, Action<AppSession>? settle = null,
        Action<AppSession>? after = null)
    {
        // An empty state leaves its part out (M3-24: "paused-dark-1440x900").
        var name = string.Join('-', new[] { screen, state, launch.Theme, launch.Size }.Where(part => part.Length > 0));
        using var world = new SceneWorld(name);
        var actual = arrange?.Invoke(world) ?? launch;
        using var app = AppSession.Start(actual, world.DataDir);
        if (act is not null)
        {
            app.WaitFor(before ?? scene);
            act(app);
        }
        var report = app.WaitFor(scene);
        if (settle is not null)
        {
            settle(app); // a state the scene word alone does not tell (the lane digest), then the report as it is now
            report = app.WaitFor(scene);
        }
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
        after?.Invoke(app); // a step after the capture (M3-24: Resume once the paused board is captured)
        check?.Invoke(world);
    }

    /// <summary>The capture's size in device-independent pixels (the runner is at 96 DPI; a scaled display divides).</summary>
    private static (int, int) Expected(JsonElement report, (int Width, int Height, bool Printed) captured)
    {
        var scale = report.GetProperty("dpi").GetUInt32() / 96.0;
        return ((int)Math.Round(captured.Width / scale), (int)Math.Round(captured.Height / scale));
    }
}

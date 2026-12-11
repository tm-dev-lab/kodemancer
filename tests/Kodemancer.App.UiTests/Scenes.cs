using System.Text.Json;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-05 scene runner: each scene starts the real app on fixture repositories (M3-04 layers), waits for the scene the
/// app reports, captures the client area to <c>screens/&lt;screen&gt;-&lt;state&gt;-&lt;theme&gt;-&lt;size&gt;.png</c>, and only
/// then asserts: the client size, a non-blank capture, and a name on every focusable element; then (M3-16) walks it with
/// Tab and runs the accessibility pass, if any (<c>Scenes.Walkthrough.cs</c>). Scenes are independent: own data folder, own
/// projects, own app process.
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
        Run("board", "new-project", new Launch(theme, 1440, 900), "board:new-project",
            world => new Launch(theme, 1440, 900) { Path = world.EmptyProject("invoicer") }); // M3-23: no code yet, nothing to analyze

    [Fact]
    public void Board_Loading() =>
        Run("board", "loading", Dark, "board:loading", world => Dark with { Path = world.Project("invoicer", "invoicer", "invoicer-live"), HoldLoading = true });

    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Board_DamagedState(string theme) =>
        Run("board", "state-damaged", new Launch(theme, 1440, 900), "board:error",
            // M3-36: a damaged state is rebuilt from Git on open; one written by a newer Kodemancer still shows the card.
            world => new Launch(theme, 1440, 900) { Path = world.Project("invoicer", "invoicer", "invoicer-newer") });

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

    /// <summary>M3-14 (Main): the planner's two questions, waiting; reached through the Board's In line "Open".</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Conversation_Questions(string theme) =>
        Run("conversation", "questions", new Launch(theme, 1440, 900), "conversation:questions",
            world => Planning(world, theme), app => app.Press("Open Multi-currency totals"), before: "board:no-feature");

    /// <summary>M3-14 (Main): the answered questions, the plan on the right, Approve plan the one primary.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Conversation_Plan(string theme) =>
        Run("conversation", "plan", new Launch(theme, 1440, 900), "conversation:plan",
            world => Planning(world, theme), app => app.Press("Open Monthly statement for each customer"), before: "board:no-feature");

    /// <summary>M3-14 (PlannerStates D): the plan's problems in plain words, Approve off with the reason beside it.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Conversation_Problems(string theme) =>
        Run("conversation", "problems", new Launch(theme, 1440, 900), "conversation:problems",
            world => Planning(world, theme, "invoicer-planning-problems"), app => app.Press("Open Monthly statement for each customer"), before: "board:no-feature");

    /// <summary>M3-14 (PlannerStates A): the AI is working (scripted planner that holds); Stop is offered, the reply box waits.</summary>
    [Fact]
    public void Conversation_Thinking() =>
        Run("conversation", "thinking", Dark, "conversation:thinking", world => Planning(world, "dark", "invoicer-planning-problems") with { Planner = "hold" },
            app =>
            {
                app.Press("Open Monthly statement for each customer");
                app.WaitFor("conversation:problems");
                app.Press("Ask the AI to fix these");
            }, before: "board:no-feature");

    /// <summary>M3-14 (PlannerStates B): the AI service did not finish (scripted); Try again and another service are offered.</summary>
    [Fact]
    public void Conversation_ServiceBusy() =>
        Run("conversation", "service-busy", Dark, "conversation:failed", world => Planning(world, "dark", "invoicer-planning-problems") with { Planner = "busy" },
            app =>
            {
                app.Press("Open Monthly statement for each customer");
                app.WaitFor("conversation:problems");
                app.Press("Ask the AI to fix these");
            }, before: "board:no-feature");

    /// <summary>M3-14 (StatesA): nothing is being planned in a new project; New feature is the one action.</summary>
    [Fact]
    public void Conversation_Empty() =>
        Run("conversation", "empty", Dark, "conversation:empty", world =>
        {
            world.Connections(1);
            return Dark with { Path = world.CheckedOut("ledgerly", "ledgerly"), Planner = "hold" }; // M3-23: code, no feature yet
        }, app => app.Navigate("Conversation"), before: "board:intake-offer");

    /// <summary>M3-14 (gap2/NewFeature): the Board's New feature flyout.</summary>
    [Theory]
    [InlineData("dark")]
    [InlineData("light")]
    public void NewFeature_Flyout(string theme) =>
        Run("new-feature", "flyout", new Launch(theme, 1440, 900), "board:new-feature",
            world => Planning(world, theme), app => app.Press("New feature"), before: "board:no-feature");

    /// <summary>M3-14: "Save as idea" writes the idea (one line) and closes the flyout; nothing is planned.</summary>
    [Fact]
    public void NewFeature_SaveAsIdea_WritesTheIdea()
    {
        var project = string.Empty;
        Run("new-feature", "idea-saved", Dark, "board:no-feature", world =>
        {
            var launch = Planning(world, "dark");
            project = launch.Path!;
            return launch;
        }, app =>
        {
            app.Press("New feature");
            app.WaitFor("board:new-feature");
            app.Type("What should it do, and why? Write it the way you would tell a colleague.", "Archive invoices\nolder than 7 years");
            app.Press("Save as idea");
        }, before: "board:no-feature", check: _ =>
        {
            var spec = File.ReadAllText(Path.Combine(project, ".kodemancer", "specs", "016", "spec.md"));
            Assert.Contains("Archive invoices older than 7 years", spec, StringComparison.Ordinal);
            Assert.Contains("status: IDEA", spec, StringComparison.Ordinal);
        });
    }

    /// <summary>The planning fixtures with one AI service set up. The planner is always scripted (hold unless a scene says otherwise), so no scene can reach a real model.</summary>
    private static Launch Planning(SceneWorld world, string theme, string? extra = null)
    {
        world.Connections(1);
        var path = extra is null ? world.Project("invoicer", "invoicer", "invoicer-planning") : world.Project("invoicer", "invoicer", "invoicer-planning", extra);
        return new Launch(theme, 1440, 900) { Path = path, SpendCap = 15.00m, Planner = "hold" };
    }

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
        if (SkippedInPass(launch))
            return; // M3-16: a pass runs the dark 1440 x 900 variant only (Scenes.Walkthrough.cs)
        // An empty state leaves its part out (M3-24: "paused-dark-1440x900").
        var name = string.Join('-', new[] { screen, state, launch.Theme, launch.Size }.Where(part => part.Length > 0)) + PassSuffix;
        using var world = new SceneWorld(name);
        var actual = ForPass(arrange?.Invoke(world) ?? launch);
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
        (int Width, int Height, bool Printed) captured;
        bool blank;
        try
        {
            // M3-40: the scene word can be reported before the first frame is composed (seen once on a loaded runner:
            // one flat colour). Capture again until the frame is drawn, bounded; a blank capture still fails below.
            var drawing = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                captured = WindowImages.CaptureClient(app.Handle, file);
                blank = WindowImages.IsBlank(file);
                if (!blank || drawing.Elapsed > TimeSpan.FromSeconds(15))
                    break;
                Thread.Sleep(250);
            }
        }
        catch (System.Runtime.InteropServices.COMException ex)
        {
            // M3-15: the app died after it reported the scene (a crash while laying the page out); say why, not only "COM".
            throw new Xunit.Sdk.XunitException($"{name}: the window went away before the capture ({ex.Message}); exited: {app.HasExited}; {AppSession.CrashText(app.DataDir)}");
        }
        File.WriteAllText(Path.Combine(ScreensDir, name + ".json"), report.ToString());
        var unnamed = app.UnnamedFocusable();

        Assert.True(captured.Printed, $"{name}: PrintWindow failed");
        Assert.Equal((launch.Width, launch.Height), Expected(report, captured));
        Assert.False(blank, $"{name}: the capture is one flat colour");
        if (ChecksTheme)
            Assert.Equal(launch.Theme == "light" ? "Light" : "Dark", report.GetProperty("actualTheme").GetString());
        Assert.Equal("solid-screenshot", report.GetProperty("backdrop").GetString());
        Assert.True(unnamed.Count == 0, $"{name}: focusable elements without a name: {string.Join("; ", unnamed)}");
        CheckPass(name, report, file); // M3-16: the pass's state, and a motion capture against the still one
        var walk = Walk(app, screen, state, name); // M3-16: the Tab walk, once per screen and state
        after?.Invoke(app); // a step after the capture (M3-24: Resume once the paused board is captured)
        check?.Invoke(world);
        Assert.True(walk is null, walk);
    }

    /// <summary>The capture's size in device-independent pixels (the runner is at 96 DPI; a scaled display divides).</summary>
    private static (int, int) Expected(JsonElement report, (int Width, int Height, bool Printed) captured)
    {
        var scale = report.GetProperty("dpi").GetUInt32() / 96.0;
        return ((int)Math.Round(captured.Width / scale), (int)Math.Round(captured.Height / scale));
    }
}

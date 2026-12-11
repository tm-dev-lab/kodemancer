using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Core.Git;
using Kodemancer.Core.Tests.Git;
using Kodemancer.Core.Tests.Tools.Files;

namespace Kodemancer.Core.Tests.Delivery.Intake;

/// <summary>M3-23: the profile file, <c>write_profile</c>'s refusals, the estimate and the Git states the intake explains.</summary>
public sealed class ProjectProfileTests
{
    private static readonly string[] TwoLines = ["a\nb"];
    private static readonly string[] OneOption = ["one"];

    private static ProjectProfile Sample() => new()
    {
        AnalyzedCommit = new string('a', 40),
        AnalyzedAt = new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero),
        Files = 2140,
        Focus = "api",
        Seconds = 190,
        Usd = 0.84m,
        WhatItIs = "A web app for small businesses.",
        Layout = "api/ is the server.",
        Steps = [new ProfileStep("Install", "yarn install --frozen-lockfile"), new ProfileStep("Run the tests", "yarn test")],
        BuildNotes = "The database tests need Docker running on this PC.",
        Conventions = "Uses yarn, never npm.",
        Commands = ["yarn test *", "git status"],
        Notes = [new ProfileNote("AGENTS.md", "overview and tests"), new ProfileNote(".cursor/rules", "")],
        Question = new ProfileQuestion("Which package manager?", ["yarn, as the notes say", "npm"], 0),
    };

    [Fact]
    public void Render_ThenParse_RoundTrips()
    {
        var parsed = ProfileFormat.Parse(Sample().Render());

        Assert.True(parsed.IsSuccess, parsed.IsSuccess ? "" : parsed.Error.ToString());
        var p = parsed.Value;
        Assert.Equal(Sample().Steps, p.Steps);
        Assert.Equal(Sample().Commands, p.Commands);
        Assert.Equal(Sample().Notes, p.Notes);
        Assert.Equal(("Which package manager?", 0), (p.Question!.Text, p.Question.Recommended));
        Assert.Equal(Sample().Question!.Options, p.Question.Options);
        Assert.Equal((2140, "api", false, 190, 0.84m), (p.Files, p.Focus, p.Reviewed, p.Seconds, p.Usd));
        Assert.Equal("The database tests need Docker running on this PC.", p.BuildNotes);
    }

    [Fact]
    public void Approve_ReviewsAndRecordsTheAnswer()
    {
        var approved = ProfileFormat.Parse(Sample().Approve(1).Render()).Value;

        Assert.True(approved.Reviewed);
        Assert.Null(approved.Question);
        Assert.Equal(["Which package manager? -> npm"], approved.Decided);
    }

    [Fact]
    public void ApproveFile_WritesTheCheckedProfile_AndAMissingFileIsUnreadable()
    {
        var root = Directory.CreateTempSubdirectory("km-profile-").FullName;
        try
        {
            var paths = new DeliveryPaths(root);
            Assert.Equal(IntakeCodes.ProfileUnreadable, ProfileFormat.Approve(paths, 0).Error.Code);

            Directory.CreateDirectory(paths.Root);
            File.WriteAllText(paths.ProfileFile, Sample().Render());
            var approved = ProfileFormat.Approve(paths, null).Value;

            Assert.Equal(approved.Render(), ProfileFormat.Read(paths).Value!.Render());
            Assert.True(approved.Reviewed);
            Assert.Equal(["Which package manager? -> " + Sample().Question!.Options[Sample().Question!.Recommended]], approved.Decided);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("no front matter")]
    [InlineData("---\nprofile: 2\nanalyzed_commit: x\nanalyzed_at: 2026-12-11T09:00:00Z\n---\n## What it is\nx\n")]
    [InlineData("---\nprofile: 1\nanalyzed_commit: x\nanalyzed_at: 2026-12-11T09:00:00Z\n---\n## Layout\nx\n")]
    public void Parse_NotTheShape_IsProfileUnreadable(string text) =>
        Assert.Equal(IntakeCodes.ProfileUnreadable, ProfileFormat.Parse(text).Error.Code);

    [Fact]
    public void WriteProfile_Refuses_HeadingsUnknownNotesAndPaths()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            what_it_is = "## Injected heading",
            layout = "",
            steps = new[] { new { label = "Run: tests", command = "x" } },
            conventions = "",
            commands = TwoLines,
            notes = new[] { new { path = "../etc/passwd", holds = "x" } },
            path = "elsewhere.md",
            question = new { text = "Which?", options = OneOption, recommended = 3 },
        }));
        var r = WriteProfileTool.Validate(doc.RootElement, ["AGENTS.md"]);

        Assert.False(r.IsSuccess);
        Assert.Equal(7, r.Error.Count);
    }

    /// <summary>LTP-072: commands the app's list would refuse are refused to the model, so it proposes exact ones.</summary>
    [Fact]
    public void WriteProfile_BroadCommands_AreRefusedToTheModel()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            what_it_is = "A ledger.",
            layout = "",
            steps = Array.Empty<object>(),
            conventions = "",
            commands = BroadCommands,
        }));
        var r = WriteProfileTool.Validate(doc.RootElement, []);

        Assert.Equal(3, r.Error.Count);
        Assert.Contains(r.Error, e => e.Contains("`node *`", StringComparison.Ordinal));
    }

    private static readonly string[] BroadCommands = ["node *", "* --version", "sudo make install", "git  status *"];

    [Fact]
    public async Task WriteProfile_WritesExactlyTheProfileFile()
    {
        using var ws = new TempWorkspace();
        var paths = new DeliveryPaths(ws.Root);
        var tool = new WriteProfileTool(paths, ["AGENTS.md"], c => Sample() with { WhatItIs = c.WhatItIs, Question = null });
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(IntakeFixture.Profile()));

        var output = await tool.ExecuteAsync(doc.RootElement, ws.Context, default);

        Assert.False(output.IsError, output.Content);
        Assert.Equal([paths.ProfileFile], Directory.EnumerateFiles(ws.Root, "*", SearchOption.AllDirectories));
        Assert.Equal("A ledger for small shops.", ProfileFormat.Read(paths).Value!.WhatItIs);
    }

    [Fact]
    public void Estimate_RoundsAsTheMockupSays_AndLargeIsOverTheCap()
    {
        Assert.Equal(1.18m, IntakeEstimate.Usd(2140, IntakeFixture.Price)); // "About $1" for Billing API's 2,140 files
        Assert.Equal(3, IntakeEstimate.Minutes(2140));
        Assert.Null(IntakeEstimate.Usd(2140, null));
        Assert.True(IntakeEstimate.IsLarge(14_900, IntakeEstimate.Usd(14_900, IntakeFixture.Price), 2.00m));
        Assert.False(IntakeEstimate.IsLarge(2140, 1.18m, 2.00m));
        Assert.True(IntakeEstimate.IsLarge(IntakeEstimate.LargeFiles + 1, null, 2.00m));
        Assert.Equal(1.50m, IntakeEstimate.Cap(1.50m));
        Assert.Equal(2.00m, IntakeEstimate.Cap(15m));
        Assert.Equal(2.00m, IntakeEstimate.Cap(null));
    }

    [Fact]
    public void Survey_CountsTrackedFilesAndTopFolders_WithoutTheAppFolder()
    {
        using var fx = new IntakeFixture(new Dictionary<string, string>
        {
            ["a/1"] = "1", ["a/2"] = "2", ["b/1"] = "1", ["root.txt"] = "r", [".kodemancer/project.md"] = "x",
        });
        using var git = GitRepository.Open(fx.Root).Value;
        var survey = RepoSurvey.Read(git).Value;

        Assert.Equal(4, survey.Files);
        Assert.Equal([new RepoPart("a", 2), new RepoPart("b", 1)], survey.Parts);
        Assert.Equal(2, survey.FilesIn("a"));
    }

    [Fact]
    public void GitHealth_SaysEachState_AndChangesInTheAppFolderDoNotCount()
    {
        using var fx = new IntakeFixture();
        using (var clean = GitRepository.Open(fx.Root).Value)
            Assert.Equal((null, 0, true), (GitHealth.Read(clean).Value.Blocking, GitHealth.Read(clean).Value.Changed, GitHealth.Read(clean).Value.NoUpstream));

        File.WriteAllText(Path.Combine(fx.Root, "README.md"), "changed\n");
        Directory.CreateDirectory(Path.Combine(fx.Root, ".kodemancer"));
        File.WriteAllText(Path.Combine(fx.Root, ".kodemancer", "project.md"), "x");
        File.WriteAllText(Path.Combine(fx.Repo.Info.Path, "MERGE_HEAD"), fx.Repo.Head.Tip.Sha + "\n");
        using (var merging = GitRepository.Open(fx.Root).Value)
        {
            var h = GitHealth.Read(merging).Value;
            Assert.Equal((GitHealthCodes.MergeInProgress, 1), (h.Blocking, h.Changed));
        }
        File.Delete(Path.Combine(fx.Repo.Info.Path, "MERGE_HEAD"));

        LibGit2Sharp.Commands.Checkout(fx.Repo, fx.Repo.Head.Tip, new LibGit2Sharp.CheckoutOptions { CheckoutModifiers = LibGit2Sharp.CheckoutModifiers.Force });
        using (var detached = GitRepository.Open(fx.Root).Value)
            Assert.Equal(GitHealthCodes.DetachedHead, GitHealth.Read(detached).Value.Blocking);

        using var git = new GitFixture();
        using var empty = git.Init("empty");
        using var none = GitRepository.Open(empty.Info.WorkingDirectory).Value;
        Assert.Equal(GitHealthCodes.NoCommits, GitHealth.Read(none).Value.Blocking);
    }

    [Fact]
    public void AgentNotes_FindsFilesAndRuleFolders_AtTheRootAndThePart()
    {
        using var ws = new TempWorkspace();
        ws.Write("CLAUDE.md", "style");
        ws.Write(".cursor/rules/a.mdc", "a");
        ws.Write(".cursor/rules/b.md", "b");
        ws.Write(".github/copilot-instructions.md", "c");
        ws.Write("api/AGENTS.md", "api notes");
        ws.Write("web/AGENTS.md", "not this part");

        var notes = AgentNotes.Find(ws.Root, "api");

        Assert.Equal([".cursor/rules", ".github/copilot-instructions.md", "CLAUDE.md", "api/AGENTS.md"], notes.Select(n => n.Path));
        Assert.Equal(2, notes[0].Files.Count);
        Assert.True(notes[0].IsFolder);
        Assert.Contains("api notes", AgentNotes.Contents(ws.Root, notes), StringComparison.Ordinal);
    }
}

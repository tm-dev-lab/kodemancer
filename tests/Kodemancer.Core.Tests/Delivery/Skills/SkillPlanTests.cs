using System.Text;
using System.Text.Json;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.Skills;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Delivery.Planner;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Delivery.Skills;

/// <summary>
/// M3-22k: skills per role, kept in the project. The planner proposes them (simulated model), approval promotes them to
/// <c>.kodemancer/skills/</c> and binds their bytes (DLV-005, RPL-055), and a later planner sees and improves them.
/// </summary>
public sealed class SkillPlanTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private DeliveryPaths Paths => new(_ws.Root);

    private static object Plan(string spec, string[] tasks, params object[] skills) =>
        new { spec = WritePlanToolTests.Spec(spec), tasks, skills, try_it = WritePlanToolTests.TryIt };

    private static string Task(string skills) => WritePlanToolTests.Task(skills: skills);

    private static ScriptedTurn Write(object plan) =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, "write_plan", JsonSerializer.Serialize(plan))]);

    private async Task<(PlannerOutcome Outcome, FakeModelBackend Backend)> PlanAsync(string spec, object plan)
    {
        var backend = new FakeModelBackend([Write(plan), ScriptedTurn.FromText("Plan written.")]);
        var model = new ResolvedModel(Tier.Deep, "deep", "planner-model", null, ProtocolFamily.ChatCompletions, "lab", backend);
        var outcome = await new PlannerSession(_ => model).RunAsync(new PlannerRequest(_ws.Root, spec, "Add report export.", null, false), default);
        return (outcome, backend);
    }

    /// <summary>What approval does with the skills (the Hosting service adds the commit and the state).</summary>
    private SkillPlanResult Approve(string spec)
    {
        var tasks = TaskSet.Parse(Directory.GetFiles(Paths.TasksDir(spec)).Select(f => (Path.GetFileName(f), File.ReadAllText(f))).ToList());
        var resolved = SkillPlan.Resolve(Paths, spec, tasks.Tasks, promote: true);
        Assert.Empty(resolved.Errors);
        Assert.Null(SkillPlan.Apply(Paths, spec, resolved.Skills, recordApproval: true));
        return resolved;
    }

    private string ProjectSkill(string name) => File.ReadAllText(Paths.SkillFile(name));

    [Fact]
    public async Task PlanAndApprove_BuilderAndReviewerSkills_PromotedToTheProjectWithTheirRoles_RPL055()
    {
        var (outcome, _) = await PlanAsync("S1", Plan("S1", [Task("[export-build, export-review]")],
            WritePlanToolTests.Skill("export-build", "builder", "Write files through `src/io/`."),
            WritePlanToolTests.Skill("export-review", "reviewer", "Check every export closes its file.", "What to check in exports")));
        Assert.Equal(PlannerEnd.Planned, outcome.End);
        Assert.False(Directory.Exists(Paths.SkillsDir)); // the planner never writes the project folder

        var approved = Approve("S1");

        Assert.Equal([SkillChange.New, SkillChange.New], approved.Skills.Select(s => s.Change));
        Assert.Equal(SkillRole.Builder, SkillDocument.Read("export-build", ProjectSkill("export-build")).Role);
        Assert.Equal(SkillRole.Reviewer, SkillDocument.Read("export-review", ProjectSkill("export-review")).Role);
        Assert.Equal(ProjectSkill("export-review"), File.ReadAllText(Paths.SpecSkillFile("S1", "export-review")));
        var ledger = ProjectSkills.LoadLedger(Paths).Value.Skills;
        Assert.Equal(AtomicFile.Hash(File.ReadAllBytes(Paths.SkillFile("export-build"))), ledger["export-build"]);
    }

    [Fact]
    public async Task SecondPlan_SeesTheFirstsSkillsAndProposesAnImprovement_ApprovalReplacesIt_RPL055()
    {
        await PlanAsync("S1", Plan("S1", [Task("[export-review]")],
            WritePlanToolTests.Skill("export-review", "reviewer", "Check every export closes its file.", "What to check in exports")));
        Approve("S1");
        var before = ProjectSkill("export-review");

        var (outcome, backend) = await PlanAsync("S2", Plan("S2", [Task("[export-review]")],
            WritePlanToolTests.Skill("export-review", "reviewer", "Check every export closes its file and names it after the report.", "What to check in exports")));

        Assert.Equal(PlannerEnd.Planned, outcome.End);
        var snapshot = backend.Requests[0].Messages[1].Text;
        Assert.Contains("## Project skills", snapshot, StringComparison.Ordinal);
        Assert.Contains("- export-review (reviewer): What to check in exports\n", snapshot, StringComparison.Ordinal);
        Assert.Equal(before, ProjectSkill("export-review")); // proposed, not applied
        var draft = SkillDocument.Read("export-review", File.ReadAllText(Paths.SpecSkillFile("S2", "export-review")));
        Assert.Equal(AtomicFile.Hash(Encoding.UTF8.GetBytes(before)), draft.Replaces);

        var approved = Approve("S2");

        Assert.Equal(SkillChange.Changed, Assert.Single(approved.Skills).Change);
        Assert.Contains("names it after the report", ProjectSkill("export-review"), StringComparison.Ordinal);
        Assert.DoesNotContain("replaces:", ProjectSkill("export-review"), StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(Paths.SpecSkillFile("S1", "export-review"))); // S1 keeps the bytes approved for it
    }

    [Fact]
    public async Task Resolve_ProjectSkillEditedAfterThePlanWasWritten_ChangedOnDiskError()
    {
        _ws.Write(".kodemancer/skills/style/SKILL.md", new SkillDocument("style", SkillRole.Builder, "Style", "Tabs.").Render());
        await PlanAsync("S1", Plan("S1", [Task("[style]")], WritePlanToolTests.Skill("style", "builder", "Spaces.")));
        _ws.Write(".kodemancer/skills/style/SKILL.md", "edited by hand\n");

        var tasks = TaskSet.Parse([("T01.md", Task("[style]"))]).Tasks;
        var resolved = SkillPlan.Resolve(Paths, "S1", tasks, promote: true);

        Assert.Equal(SkillCodes.ChangedOnDisk, Assert.Single(resolved.Errors).Code);
        Assert.Equal("edited by hand\n", ProjectSkill("style"));
    }

    [Fact]
    public void Resolve_ReusedSkillChangedOutsideAPlan_WarnsAndCopiesItIntoTheSpecAtApproval()
    {
        _ws.Write(".kodemancer/skills/style/SKILL.md", new SkillDocument("style", SkillRole.Builder, "Style", "Tabs.").Render());
        Assert.Null(ProjectSkills.Record(Paths, new Dictionary<string, string> { ["style"] = "0000" }));
        var tasks = TaskSet.Parse([("T01.md", Task("[style]"))]).Tasks;

        var resolved = SkillPlan.Resolve(Paths, "S1", tasks, promote: true);
        Assert.Null(SkillPlan.Apply(Paths, "S1", resolved.Skills, recordApproval: true));

        Assert.Empty(resolved.Errors);
        Assert.Equal(SkillCodes.EditedOutsidePlan, Assert.Single(resolved.Warnings).Code);
        Assert.Equal(ProjectSkill("style"), File.ReadAllText(Paths.SpecSkillFile("S1", "style")));
        Assert.True(Assert.Single(ProjectSkills.List(Paths).Value).Approved); // approving the plan approved its text
    }

    [Fact]
    public async Task Resolve_ImprovementOverASkillChangedOutsideAPlan_WarnsAndFlagsIt_ReviewF01()
    {
        await PlanAsync("S1", Plan("S1", [Task("[style]")], WritePlanToolTests.Skill("style", "builder", "Tabs.")));
        Approve("S1");
        _ws.Write(".kodemancer/skills/style/SKILL.md", "the person's own text\n"); // hand-edited: no longer the ledger's hash
        await PlanAsync("S2", Plan("S2", [Task("[style]")], WritePlanToolTests.Skill("style", "builder", "Spaces.")));

        var resolved = SkillPlan.Resolve(Paths, "S2", TaskSet.Parse([("T01.md", Task("[style]"))]).Tasks, promote: true);

        Assert.Empty(resolved.Errors); // the planner saw that text (replaces matches): a person decides, not the check
        Assert.Equal(SkillCodes.EditedOutsidePlan, Assert.Single(resolved.Warnings).Code);
        var skill = Assert.Single(resolved.Skills);
        Assert.Equal((SkillChange.Changed, true), (skill.Change, skill.EditedOutsidePlan));
    }

    [Fact]
    public void Resolve_HandWrittenProjectSkillOverTheLimit_WarnsItIsCut_RPL055()
    {
        _ws.Write(".kodemancer/skills/big/SKILL.md", new SkillDocument("big", SkillRole.Builder, "Big", new string('x', 3000)).Render());
        Assert.Null(ProjectSkills.Record(Paths, new Dictionary<string, string> { ["big"] = AtomicFile.Hash(File.ReadAllBytes(Paths.SkillFile("big"))) }));

        var resolved = SkillPlan.Resolve(Paths, "S1", TaskSet.Parse([("T01.md", Task("[big]"))]).Tasks, promote: true);

        Assert.Equal(SkillCodes.TooLarge, Assert.Single(resolved.Warnings).Code);
    }

    [Theory]
    [InlineData("[nothing-here]", SkillCodes.Missing)]
    [InlineData("[\"../escape\"]", DeliveryCodes.InvalidId)]
    [InlineData("[Style]", SkillCodes.NameClash)]
    public void Resolve_MissingInvalidOrCaseClashingName_PlanError(string skills, string code)
    {
        _ws.Write(".kodemancer/skills/style/SKILL.md", "x");
        var tasks = TaskSet.Parse([("T01.md", Task(skills))]).Tasks;

        var resolved = SkillPlan.Resolve(Paths, "S1", tasks, promote: true);

        Assert.Equal(code, Assert.Single(resolved.Errors).Code);
        Assert.False(File.Exists(Path.Combine(_ws.Root, "escape", SkillDocument.FileName)));
    }

    [Fact]
    public void Resolve_ReapprovalOfAnOlderPlanNamingAMissingSkill_LeftOutAsBefore()
    {
        var tasks = TaskSet.Parse([("T01.md", Task("[nothing-here]"))]).Tasks;

        var resolved = SkillPlan.Resolve(Paths, "S1", tasks, promote: false);

        Assert.Empty(resolved.Errors);
        Assert.Empty(SkillPlan.Hashes(resolved.Skills));
    }

    [Fact]
    public void Resolve_LinkedProjectSkillFolder_RefusedNotFollowed()
    {
        _ws.Write("src/SKILL.md", "outside");
        Directory.CreateDirectory(Paths.SkillsDir);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(Paths.SkillsDir, "style"), Path.Combine(_ws.Root, "src"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // No symlink privilege (Windows without developer mode): nothing to prove here.
        }
        var resolved = SkillPlan.Resolve(Paths, "S1", TaskSet.Parse([("T01.md", Task("[style]"))]).Tasks, promote: true);

        Assert.Equal(SkillCodes.PathRefused, Assert.Single(resolved.Errors).Code);
    }

    [Theory]
    [InlineData("tester", "Body.", PlannerCodes.PlanInvalid)]
    [InlineData("builder", "---\nname: x\n---\nBody.", PlannerCodes.PlanInvalid)]
    public void Validate_BadRoleOrHeaderInTheBody_Refused(string role, string content, string code)
    {
        var args = JsonSerializer.SerializeToElement(Plan("S1", [Task("[x]")], WritePlanToolTests.Skill("x", role, content)));

        var result = WritePlanTool.Validate(args, "S1");

        Assert.Contains(result.Error, e => e.Code == code && e.Detail.Contains("skill `x`", StringComparison.Ordinal));
    }

    [Fact]
    public void Brief_ManySkills_BoundedAndMarksTheUnapproved()
    {
        for (var i = 0; i < 40; i++)
            _ws.Write($".kodemancer/skills/s{i:D2}/SKILL.md", new SkillDocument($"s{i:D2}", SkillRole.Reviewer, new string('d', 300), "Body.").Render());

        var brief = ProjectSkills.Brief(_ws.Root);

        Assert.True(Encoding.UTF8.GetByteCount(brief) <= ProjectSkills.BriefBytes + 200, $"{brief.Length}");
        Assert.Contains("- s00 (reviewer): ", brief, StringComparison.Ordinal);
        Assert.Contains("[changed outside a plan, not approved]", brief, StringComparison.Ordinal);
        Assert.Contains("more not listed", brief, StringComparison.Ordinal);
        Assert.Equal("", ProjectSkills.Brief(Path.Combine(_ws.Root, "empty")));
    }

    [Fact]
    public void Read_FileWithoutFrontMatter_IsALegacyBuilderSkill()
    {
        var doc = SkillDocument.Read("old", "# Old skill\nUse the CLI.\n");

        Assert.Equal(SkillRole.Builder, doc.Role);
        Assert.Equal("# Old skill\nUse the CLI.\n", doc.Body);
        Assert.Equal(Encoding.UTF8.GetBytes("# Old"), SkillDocument.Approved(Encoding.UTF8.GetBytes("# Old")));
    }

    [Fact]
    public void GitIgnore_ProjectSkills_AreNotIgnored()
    {
        Assert.DoesNotContain("skills", DeliveryPaths.GitIgnoreContent, StringComparison.Ordinal);
    }
}

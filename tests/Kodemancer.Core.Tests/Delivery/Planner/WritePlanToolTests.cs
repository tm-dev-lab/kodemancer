using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tests.Tools.Files;

namespace Kodemancer.Core.Tests.Delivery.Planner;

public sealed class WritePlanToolTests : IDisposable
{
    private const string Folder = ".kodemancer/specs/S1";
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    internal static string Spec(string id = "S1", string status = "DRAFT") =>
        PlannerPrompt.ExampleSpec.ReplaceLineEndings("\n").Replace("id: report-export", "id: " + id, StringComparison.Ordinal)
            .Replace("status: DRAFT", "status: " + status, StringComparison.Ordinal);

    internal static string Task(string id = "T01", string deps = "[]", string skills = "[]") =>
        PlannerPrompt.ExampleTask.ReplaceLineEndings("\n").Replace("id: T01", "id: " + id, StringComparison.Ordinal)
            .Replace("depends_on: []", "depends_on: " + deps, StringComparison.Ordinal).Replace("skills: []", "skills: " + skills, StringComparison.Ordinal);

    internal static object Plan(params string[] tasks) => new { spec = Spec(), tasks, try_it = TryIt };

    /// <summary>M3-22i: a valid <c>try_it</c> (required by write_plan).</summary>
    internal static readonly object TryIt = new { kind = "none", summary = "Nothing to run: the export is used by a later feature.", area = "the export code", why_nothing = "The export has no screen yet." };

    /// <summary>M3-22k: a proposed skill as the planner sends it (the app writes the header).</summary>
    internal static object Skill(string name, string role, string content, string description = "How exporting works here") =>
        new { name, role, description, content };

    private async Task<(WritePlanTool Tool, ToolOutput Output)> Run(object args)
    {
        var tool = new WritePlanTool("S1");
        var output = await tool.ExecuteAsync(JsonSerializer.SerializeToElement(args), _ws.Context, default);
        return (tool, output);
    }

    [Fact]
    public async Task Execute_ValidPlan_WritesSpecAndTasksUnderTheSpecFolder_RPL002()
    {
        var (tool, output) = await Run(new { spec = Spec(), tasks = new[] { Task(), Task("T02", "[T01]", "[exporting]") }, try_it = TryIt, skills = new[] { Skill("exporting", "builder", "# Exporting\n") } });

        Assert.False(output.IsError, output.Content);
        var written = File.ReadAllText(_ws.PathOf($"{Folder}/spec.md"));
        Assert.StartsWith(Spec().TrimEnd() + "\n\n## How to try it\n", written, StringComparison.Ordinal); // M3-22i: the app appends try_it
        Assert.True(File.Exists(_ws.PathOf($"{Folder}/tasks/T01.md")));
        Assert.True(File.Exists(_ws.PathOf($"{Folder}/tasks/T02.md")));
        Assert.Equal("---\nname: exporting\nrole: builder\ndescription: \"How exporting works here\"\n---\n# Exporting\n",
            File.ReadAllText(_ws.PathOf($"{Folder}/skills/exporting/SKILL.md")));
        Assert.Equal(2, tool.Latest?.Tasks.Tasks.Count);
    }

    [Fact]
    public async Task Execute_SecondCall_ReplacesThePlanAndRemovesStaleFiles()
    {
        await Run(new { spec = Spec(), tasks = new[] { Task(), Task("T02", skills: "[exporting]") }, try_it = TryIt, skills = new[] { Skill("exporting", "builder", "x") } });
        var (_, output) = await Run(Plan(Task("T03")));

        Assert.False(output.IsError, output.Content);
        Assert.Equal(["T03.md"], Directory.GetFiles(_ws.PathOf($"{Folder}/tasks")).Select(Path.GetFileName));
        Assert.False(File.Exists(_ws.PathOf($"{Folder}/skills/exporting/SKILL.md")));
    }

    [Theory]
    [InlineData("other", "DRAFT", DeliveryCodes.IdMismatch)]
    [InlineData("S1", "AWAITING_APPROVAL", PlannerCodes.PlanInvalid)]
    public async Task Execute_WrongSpecIdOrStatus_RefusedAndNothingWritten(string id, string status, string code)
    {
        var (tool, output) = await Run(new { spec = Spec(id, status), tasks = new[] { Task() }, try_it = TryIt });

        Assert.True(output.IsError);
        Assert.Contains(code, output.Content, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_ws.PathOf(".kodemancer")));
        Assert.Null(tool.Latest);
    }

    [Fact]
    public async Task Execute_OneBadTask_RefusesTheWholeCallWithTheParserCode()
    {
        var (_, output) = await Run(Plan(Task(), "no front matter"));

        Assert.True(output.IsError);
        Assert.Contains(DeliveryCodes.MissingFrontMatter + ": tasks[1]", output.Content, StringComparison.Ordinal);
        Assert.False(File.Exists(_ws.PathOf($"{Folder}/spec.md")));
    }

    [Fact]
    public async Task Execute_PathOrUnlistedSkill_RefusedCoded()
    {
        var (_, withPath) = await Run(new { spec = Spec(), tasks = new[] { Task() }, try_it = TryIt, path = "src/a.cs" });
        Assert.Contains(PlannerCodes.PlanInvalid, withPath.Content, StringComparison.Ordinal);

        var (_, unlisted) = await Run(new { spec = Spec(), tasks = new[] { Task() }, try_it = TryIt, skills = new[] { Skill("x", "builder", "c") } });
        Assert.Contains(PlannerCodes.SkillUnused, unlisted.Content, StringComparison.Ordinal);

        var (_, badName) = await Run(new { spec = Spec(), tasks = new[] { Task(skills: "[x]") }, try_it = TryIt, skills = new[] { Skill("../x", "builder", "c") } });
        Assert.Contains(DeliveryCodes.InvalidId, badName.Content, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_ws.PathOf(".kodemancer")));
    }

    [Fact]
    public async Task Execute_LinkedSpecFolder_IsRefusedNotFollowed()
    {
        Directory.CreateDirectory(_ws.PathOf(".kodemancer/specs"));
        Directory.CreateDirectory(_ws.PathOf("src"));
        try
        {
            Directory.CreateSymbolicLink(_ws.PathOf(Folder), Path.Combine(_ws.Root, "src"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // No symlink privilege (Windows without developer mode): nothing to prove here.
        }
        var (_, output) = await Run(Plan(Task()));

        Assert.True(output.IsError);
        Assert.StartsWith("error: " + PlannerCodes.PlanPathRefused, output.Content, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_ws.Root, "src", "spec.md")));
    }

    [Fact]
    public async Task Execute_LinkedSkillFolder_IsNotFollowed()
    {
        _ws.Write("src/SKILL.md", "not the planner's");
        Directory.CreateDirectory(_ws.PathOf($"{Folder}/skills"));
        try
        {
            Directory.CreateSymbolicLink(_ws.PathOf($"{Folder}/skills/evil"), Path.Combine(_ws.Root, "src"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return; // No symlink privilege (Windows without developer mode): nothing to prove here.
        }
        var (_, output) = await Run(Plan(Task()));

        Assert.False(output.IsError, output.Content);
        Assert.Contains("warning: " + PlannerCodes.PlanPathRefused, output.Content, StringComparison.Ordinal);
        Assert.Equal("not the planner's", File.ReadAllText(_ws.PathOf("src/SKILL.md")));
    }

    [Fact]
    public async Task Execute_TaskIdDifferingOnlyByCaseFromAnExistingFile_IsIdMismatchBeforeAnyWrite()
    {
        await Run(Plan(Task()));
        var before = File.ReadAllText(_ws.PathOf($"{Folder}/tasks/T01.md"));
        var (_, output) = await Run(new { spec = Spec().Replace("title: Export reports as files", "title: Changed", StringComparison.Ordinal), tasks = new[] { Task("t01") }, try_it = TryIt });

        Assert.True(output.IsError);
        Assert.Contains(DeliveryCodes.IdMismatch, output.Content, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(_ws.PathOf($"{Folder}/tasks/T01.md")));
        Assert.DoesNotContain("Changed", File.ReadAllText(_ws.PathOf($"{Folder}/spec.md")), StringComparison.Ordinal);
    }
}

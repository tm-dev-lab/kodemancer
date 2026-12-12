using System.Text.Json;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Delivery.TryIt;
using Kodemancer.Core.Tests.Delivery.Planner;
using Kodemancer.Core.Tests.Tools.Files;

namespace Kodemancer.Core.Tests.Delivery.TryIt;

/// <summary>M3-22i (gap5 PlanTryIt, PlanTryItNothing): the planner's try_it, checked by write_plan and approved inside spec.md.</summary>
public sealed class TryItFieldsTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    internal static object Run => new
    {
        kind = "run",
        summary = "Start the shop with `npm start`, then open `localhost:3000` in a browser: browse the parts, fill a cart and check out.",
        steps = new object[]
        {
            new { label = "Install what it needs", command = "npm ci" },
            new { label = "Start the shop", command = "npm start", note = "It keeps running until you close the terminal or press Ctrl+C." },
            new { label = "Run its tests", command = "npm test" },
        },
        look_at = new { text = "Open the shop in your browser, then browse the parts, fill a cart and check out.", address = "http://localhost:3000" },
        request = new { text = "The catalog as data, with each part and its price.", command = "curl http://localhost:3000/api/parts" },
        source = new { file = "README.md", section = "Running the shop" },
    };

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);

    [Fact]
    public void Parse_RunWithStepsLookAtRequestAndSource_ReadsEveryField()
    {
        var parsed = TryItFields.Parse(Json(Run));

        Assert.True(parsed.IsSuccess, parsed.IsSuccess ? "" : string.Join("; ", parsed.Error.Select(e => e.Detail)));
        var plan = parsed.Value;
        Assert.Equal(TryItKind.Run, plan.Kind);
        Assert.Equal(["npm ci", "npm start", "npm test"], plan.Steps.Select(s => s.Command));
        Assert.Equal("It keeps running until you close the terminal or press Ctrl+C.", plan.Steps[1].Note);
        Assert.Equal("http://localhost:3000", plan.LookAt?.Address);
        Assert.Equal(new TryItSource("README.md", "Running the shop"), plan.Source);
    }

    [Theory]
    [InlineData("""{"kind":"run","summary":"Start it."}""", "at least one step")]
    [InlineData("""{"kind":"library","summary":"A part.","usage":"x()"}""", "needs `where` and `usage`")]
    [InlineData("""{"kind":"none","summary":"Nothing."}""", "needs `area` and `why_nothing`")]
    [InlineData("""{"kind":"later","summary":"x"}""", "`kind` must be")]
    [InlineData("""{"kind":"none","summary":"x","area":"a","why_nothing":"b","steps":[]}""", "`steps` does not belong to kind `none`")]
    [InlineData("""{"kind":"run","summary":"x","steps":[{"label":"Start","command":"a\nb"}]}""", "must be one line")]
    [InlineData("""{"kind":"library","summary":"x","usage":"f()","where":{"path":"../x.ts","symbol":"f","text":"t"}}""", "relative path inside the project")]
    [InlineData("""{"kind":"library","summary":"x","usage":"f()","where":{"path":"C:/x.ts","symbol":"f","text":"t"}}""", "relative path inside the project")]
    [InlineData("""{"kind":"none","summary":"x","area":"a","why_nothing":"b","price":"$3"}""", "unknown field `price`")]
    public void Parse_BrokenRule_IsCodedTryItInvalid(string json, string detail)
    {
        using var doc = JsonDocument.Parse(json);
        var parsed = TryItFields.Parse(doc.RootElement);

        Assert.False(parsed.IsSuccess);
        Assert.All(parsed.Error, e => Assert.Equal(TryItCodes.Invalid, e.Code));
        Assert.Contains(parsed.Error, e => e.Detail.Contains(detail, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{"kind":"run","summary":"x","steps":[{"label":"Start","command":"a"}],"source":{"file":".kodemancer/specs/012/spec.md"}}""", TryItCodes.AppFolder)]
    [InlineData("""{"kind":"run","summary":"x","steps":[{"label":"Start","command":"a"}],"source":{"file":".Kodemancer/skills/x/SKILL.md"}}""", TryItCodes.AppFolder)]
    [InlineData("""{"kind":"library","summary":"x","usage":"f()","where":{"path":".kodemancer/specs/012/tasks/T01.md","symbol":"f","text":"t"}}""", TryItCodes.AppFolder)]
    [InlineData("""{"kind":"run","summary":"x","steps":[{"label":"Start","command":"a"}],"source":{"file":"src/server.ts"}}""", TryItCodes.NotAGuide)]
    public void Parse_SourceOrWhereThePlanWroteOrNotAGuide_IsRefused_ReviewF01(string json, string code)
    {
        using var doc = JsonDocument.Parse(json);

        var parsed = TryItFields.Parse(doc.RootElement);

        Assert.False(parsed.IsSuccess);
        Assert.Contains(parsed.Error, e => e.Code == code);
    }

    [Fact]
    public void RenderSection_ThenSpecParse_GivesTheSameField()
    {
        var plan = TryItFields.Parse(Json(Run)).Value;
        var text = WritePlanToolTests.Spec().TrimEnd() + "\n\n" + plan.RenderSection();

        var spec = SpecDocument.Parse(text);

        Assert.True(spec.IsSuccess);
        Assert.Empty(spec.Value.Warnings);
        Assert.Equivalent(plan, spec.Value.TryIt, strict: true);
        Assert.Contains("## How to try it\nStart the shop with `npm start`", text, StringComparison.Ordinal); // readable as it is
    }

    [Fact]
    public void SpecParse_WithoutTheSection_HasNoTryIt_AndABrokenSectionIsAWarningNotARefusal()
    {
        Assert.Null(SpecDocument.Parse(WritePlanToolTests.Spec()).Value.TryIt);

        var broken = SpecDocument.Parse(WritePlanToolTests.Spec().TrimEnd() + "\n\n## How to try it\nRun it.\n");

        Assert.True(broken.IsSuccess);
        Assert.Null(broken.Value.TryIt);
        Assert.Contains(broken.Value.Warnings, w => w.Code == TryItCodes.Invalid);
    }

    [Fact]
    public async Task WritePlan_WithoutTryIt_IsRefusedWithTryItMissing_AndNothingIsWritten()
    {
        var output = await new WritePlanTool("S1").ExecuteAsync(Json(new { spec = WritePlanToolTests.Spec(), tasks = new[] { WritePlanToolTests.Task() } }), _ws.Context, default);

        Assert.True(output.IsError);
        Assert.Contains(TryItCodes.Missing, output.Content, StringComparison.Ordinal);
        Assert.False(Directory.Exists(_ws.PathOf(".kodemancer")));
    }

    [Fact]
    public async Task WritePlan_SpecWithItsOwnTryItSection_IsRefused_TheAppWritesIt()
    {
        var spec = WritePlanToolTests.Spec().TrimEnd() + "\n## How to try it\nRun it.\n";
        var output = await new WritePlanTool("S1").ExecuteAsync(Json(new { spec, tasks = new[] { WritePlanToolTests.Task() }, try_it = WritePlanToolTests.TryIt }), _ws.Context, default);

        Assert.True(output.IsError);
        Assert.Contains("the app writes it from `try_it`", output.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WritePlan_ValidTryIt_IsInTheDraftSpec_ApprovedWithThePlan()
    {
        var tool = new WritePlanTool("S1");
        var output = await tool.ExecuteAsync(Json(new { spec = WritePlanToolTests.Spec(), tasks = new[] { WritePlanToolTests.Task() }, try_it = Run }), _ws.Context, default);

        Assert.False(output.IsError, output.Content);
        Assert.Equal(TryItKind.Run, tool.Latest?.Spec.TryIt?.Kind);
        var onDisk = SpecDocument.Parse(File.ReadAllText(_ws.PathOf(".kodemancer/specs/S1/spec.md")));
        Assert.Equal(3, onDisk.Value.TryIt?.Steps.Count);
    }

    [Fact]
    public void WritePlanSchema_RequiresTryIt()
    {
        var schema = new WritePlanTool("S1").Definition.ParametersSchema;

        Assert.Contains("try_it", schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }
}

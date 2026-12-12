using System.Text.Json;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Plan;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Delivery.Plan;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Testing.Fakes;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Core.Tests.Delivery.Planner;

/// <summary>
/// M3-22c with the LLM simulation (a scripted backend, no key): real scope gaps join RPL-030's one correction, so the person gets
/// a plan without them when the planner can fix it; ignored output never costs a turn.
/// </summary>
public sealed class PlannerScopeCorrectionTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private static ScriptedTurn WritePlan(object plan) =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, "write_plan", JsonSerializer.Serialize(plan))]);

    private static ScriptedTurn Done() => ScriptedTurn.FromText("Plan written.");

    private static (PlannerSession, FakeModelBackend) Session(params ScriptedTurn[] turns)
    {
        var backend = new FakeModelBackend(turns);
        var model = new ResolvedModel(Tier.Deep, "deep", "planner-model", null, ProtocolFamily.ChatCompletions, "lab", backend);
        return (new PlannerSession(_ => model), backend);
    }

    /// <summary>The owner's plan as the planner wrote it, with <paramref name="t06"/> in place of task 6 when given.</summary>
    private static object OwnerPlan(string? t06 = null)
    {
        var dir = FixtureRepo.SourcePath(ScopeCiteCheckTests.OwnerPlan);
        var spec = File.ReadAllText(Path.Combine(dir, "spec.md"));
        var tasks = Directory.GetFiles(Path.Combine(dir, "tasks"), "*.md").Order(StringComparer.Ordinal).Select(File.ReadAllText).ToList();
        if (t06 is not null)
            tasks[^1] = t06;
        return new { spec, tasks, try_it = WritePlanToolTests.TryIt };
    }

    private static string OwnerTask06() =>
        File.ReadAllText(Path.Combine(FixtureRepo.SourcePath(ScopeCiteCheckTests.OwnerPlan), "tasks", "T06.md"));

    private PlannerRequest Request() => new(_ws.Root, "001", "Gostaria de criar um petshop para cães robôs", null, false);

    [Fact]
    public async Task RunAsync_OwnersPlan_PlannedInOneTurnWithNoScopeWarning_M3_22c()
    {
        var (session, backend) = Session(WritePlan(OwnerPlan()), Done());
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.DoesNotContain(r.Report!.Warnings, w => w.Code == PlanCodes.ScopeCite);
        Assert.Equal(2, backend.TurnsPlayed); // dist/, node_modules/, src/, tests/ and /api/ cost no correction
    }

    [Fact]
    public async Task RunAsync_RealScopeGap_FixedInTheCorrectionBeforeThePersonSeesIt_RPL030()
    {
        var gap = OwnerTask06().Replace("4. Informa", "4. Acrescenta o script docs ao package.json.\n5. Informa", StringComparison.Ordinal);
        var fixedTask = gap.Replace("scope: [README.md]", "scope: [README.md, package.json]", StringComparison.Ordinal);
        var (session, backend) = Session(WritePlan(OwnerPlan(gap)), Done(), WritePlan(OwnerPlan(fixedTask)), Done());
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        var correction = backend.Requests[2].Messages[^1].Text;
        Assert.Contains(PlanCodes.ScopeCite, correction, StringComparison.Ordinal);
        Assert.Contains("T06 cites `package.json`", correction, StringComparison.Ordinal);
        Assert.DoesNotContain(r.Report!.Warnings, w => w.Code == PlanCodes.ScopeCite);
    }

    [Fact]
    public async Task RunAsync_ScopeGapLeftAfterTheCorrection_PlannedWithTheNamedWarningAndNoSecondTurn_RPL031()
    {
        var gap = OwnerTask06().Replace("4. Informa", "4. Acrescenta o script docs ao package.json.\n5. Informa", StringComparison.Ordinal);
        var (session, backend) = Session(WritePlan(OwnerPlan(gap)), Done(), Done());
        var r = await session.RunAsync(Request(), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        var cite = Assert.Single(r.Report!.Warnings, w => w.Code == PlanCodes.ScopeCite);
        Assert.Equal("package.json", cite.Path);
        Assert.Equal(3, backend.TurnsPlayed); // one correction only: warnings never block nor buy the M3-36 retry
    }
}

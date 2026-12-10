using System.Text.Json;
using Kodemancer.Core.Binding;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Planner;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Delivery.Planner;

/// <summary>M3-14 "Ask for changes": a written plan changes only through the planner, with the change kept in its state.</summary>
public sealed class PlannerChangeTests : IDisposable
{
    private readonly TempWorkspace _ws = new();

    public void Dispose() => _ws.Dispose();

    private static ScriptedTurn Call(string name, object args) =>
        ScriptedTurn.FromToolCalls([new FakeToolCall(null, name, JsonSerializer.Serialize(args))]);

    private static (PlannerSession Session, FakeModelBackend Backend) Session(params ScriptedTurn[] turns)
    {
        var backend = new FakeModelBackend(turns);
        var model = new ResolvedModel(Tier.Deep, "deep", "planner-model", null, ProtocolFamily.ChatCompletions, "lab", backend);
        return (new PlannerSession(_ => model), backend);
    }

    private PlannerRequest Request(string? change = null, IReadOnlyList<PlanAnswer>? answers = null) =>
        new(_ws.Root, "S1", "Add report export.", answers, Change: change);

    private PlannerState State() => new PlannerStore(new DeliveryPaths(_ws.Root), "S1").Load().Value!;

    private async Task Planned()
    {
        var (session, _) = Session(Call("write_plan", WritePlanToolTests.Plan(WritePlanToolTests.Task())), ScriptedTurn.FromText("Plan written."));
        Assert.Equal(PlannerEnd.Planned, (await session.RunAsync(Request(), default)).End);
    }

    [Fact]
    public async Task RunAsync_ChangeOnACheckedPlan_RunsThePlannerWithTheChangeInTheSnapshot()
    {
        await Planned();
        Assert.Equal(PlannerPhase.Checked, State().Phase);

        var (session, backend) = Session(Call("write_plan", WritePlanToolTests.Plan(WritePlanToolTests.Task())), ScriptedTurn.FromText("Rewritten."));
        var r = await session.RunAsync(Request("Make the button\nits own task."), default);

        Assert.Equal(PlannerEnd.Planned, r.End);
        Assert.Equal(2, backend.TurnsPlayed);
        var opening = backend.Requests[0].Messages[1].Text;
        Assert.Contains("## Changes the user asked for", opening, StringComparison.Ordinal);
        Assert.Contains("- Make the button its own task.", opening, StringComparison.Ordinal);
        Assert.Equal(["Make the button\nits own task."], State().Changes);
        Assert.Equal(PlannerPhase.Checked, State().Phase);
    }

    [Fact]
    public async Task RunAsync_WithoutAChange_ACheckedPlanStillNeedsNoModelCall()
    {
        await Planned();
        var (session, backend) = Session();

        Assert.Equal(PlannerEnd.Planned, (await session.RunAsync(Request(), default)).End);
        Assert.Equal(0, backend.TurnsPlayed);
    }

    [Fact]
    public async Task RunAsync_ChangeWhileQuestionsWait_IsRefusedAndNothingRuns()
    {
        var (first, _) = Session(Call("ask_questions", new { questions = new[] { PlanQuestionsTests.Question() } }), ScriptedTurn.FromText("Asked."));
        await first.RunAsync(Request(), default);
        var (session, backend) = Session();

        var r = await session.RunAsync(Request("Something else"), default);

        Assert.Equal(PlannerCodes.ChangeNotNow, r.Code);
        Assert.Equal(0, backend.TurnsPlayed);
        Assert.Empty(State().Changes);
    }

    [Fact]
    public async Task RunAsync_ChangeWithNothingPlannedYet_IsRefused()
    {
        var (session, backend) = Session();

        var r = await session.RunAsync(Request("Change it"), default);

        Assert.Equal(PlannerCodes.ChangeNotNow, r.Code);
        Assert.Equal(0, backend.TurnsPlayed);
        Assert.False(File.Exists(new DeliveryPaths(_ws.Root).PlannerFile("S1")));
    }

    [Fact]
    public async Task RunAsync_SecretInAChange_IsRedactedInTheStateFile_DLV048()
    {
        await Planned();
        var key = "sk-" + "test" + new string('k', 24);
        var (session, backend) = Session(Call("write_plan", WritePlanToolTests.Plan(WritePlanToolTests.Task())), ScriptedTurn.FromText("Done."));

        await session.RunAsync(Request("use key " + key), default);

        Assert.DoesNotContain(key, backend.Requests[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain(key, File.ReadAllText(new DeliveryPaths(_ws.Root).PlannerFile("S1")), StringComparison.Ordinal);
    }

    [Fact]
    public void Load_AStateWrittenBeforeChanges_HasNone()
    {
        var paths = new DeliveryPaths(_ws.Root);
        Directory.CreateDirectory(paths.StateDir);
        File.WriteAllText(paths.PlannerFile("S1"),
            """{"version":1,"spec_id":"S1","request":"r","phase":"PLANNING","questions":[],"answers":[],"turns":0}""");

        var loaded = new PlannerStore(paths, "S1").Load();

        Assert.True(loaded.IsSuccess, loaded.IsSuccess ? null : loaded.Error.ToString());
        Assert.Empty(loaded.Value!.Changes);
    }
}

using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Testing.Tests.Fakes;

public class FakeModelBackendTests
{
    private static ModelRequest Request(string text) => new("fake-model", [ChatMessage.User(text)]);

    [Fact]
    public async Task CompleteAsync_Script_PlaysTurnsInOrder()
    {
        var backend = FakeScript.Create()
            .Text("first")
            .ToolCall("write_file", new { path = "a.txt", content = "x" })
            .Text("third")
            .Build();

        var r1 = await backend.CompleteAsync(Request("1"), CancellationToken.None);
        var r2 = await backend.CompleteAsync(Request("2"), CancellationToken.None);
        var r3 = await backend.CompleteAsync(Request("3"), CancellationToken.None);

        Assert.Equal("first", r1.Value.Message.Text);
        Assert.Equal(StopReason.EndTurn, r1.Value.StopReason);
        var call = Assert.Single(r2.Value.Message.ToolCalls);
        Assert.Equal("write_file", call.Name);
        Assert.Equal("a.txt", JsonDocument.Parse(call.ArgumentsJson).RootElement.GetProperty("path").GetString());
        Assert.False(string.IsNullOrWhiteSpace(call.Id));
        Assert.Equal(StopReason.ToolCalls, r2.Value.StopReason);
        Assert.Equal("third", r3.Value.Message.Text);
        Assert.Equal(3, backend.TurnsPlayed);
    }

    [Fact]
    public async Task CompleteAsync_TextAndTools_ReturnsBoth()
    {
        var backend = FakeScript.Create()
            .TextAndToolCalls("working", new FakeToolCall("c1", "read_file", """{"path":"x"}"""))
            .Build();

        var r = await backend.CompleteAsync(Request("go"), CancellationToken.None);

        Assert.Equal("working", r.Value.Message.Text);
        Assert.Equal("c1", Assert.Single(r.Value.Message.ToolCalls).Id);
    }

    [Fact]
    public async Task CompleteAsync_ScriptExhausted_ReturnsNoFinalError()
    {
        var backend = FakeScript.Create().Text("only").Build();
        await backend.CompleteAsync(Request("1"), CancellationToken.None);

        var r = await backend.CompleteAsync(Request("2"), CancellationToken.None);

        Assert.Equal(new ProviderError.InvalidConfig("fake_script_exhausted"), r.Error);
    }

    [Fact]
    public async Task CompleteAsync_RecordsEveryRequest()
    {
        var tool = new ToolDefinition("write_file", "Write", JsonDocument.Parse("{}").RootElement);
        var backend = FakeScript.Create().Text("a").Error(new ProviderError.Timeout()).Build();
        var req = Request("hello") with { Tools = [tool] };

        await backend.CompleteAsync(req, CancellationToken.None);
        await backend.CompleteAsync(Request("again"), CancellationToken.None);

        Assert.Equal(2, backend.Requests.Count);
        Assert.Equal("hello", backend.Requests[0].Messages[0].Text);
        Assert.Equal("write_file", Assert.Single(backend.Requests[0].Tools).Name);
        Assert.Equal("again", backend.Requests[1].Messages[0].Text);
    }

    [Fact]
    public async Task CompleteAsync_ErrorTurn_ReturnsProviderError()
    {
        var backend = FakeScript.Create().Error(new ProviderError.HttpStatus(503)).Text("after").Build();

        var r1 = await backend.CompleteAsync(Request("1"), CancellationToken.None);
        var r2 = await backend.CompleteAsync(Request("2"), CancellationToken.None);

        Assert.Equal(new ProviderError.HttpStatus(503), r1.Error);
        Assert.Equal("after", r2.Value.Message.Text);
    }

    [Fact]
    public async Task StreamAsync_StreamTurn_YieldsDeltasThenCompleted()
    {
        var backend = FakeScript.Create().StreamText("hel", "lo").Build();

        var events = await Collect(backend.StreamAsync(Request("s"), CancellationToken.None));

        Assert.Equal(new StreamEvent.TextDelta("hel"), events[0]);
        Assert.Equal(new StreamEvent.TextDelta("lo"), events[1]);
        Assert.IsType<StreamEvent.UsageReported>(events[2]);
        var done = Assert.IsType<StreamEvent.Completed>(events[3]);
        Assert.Equal("hello", done.Response.Message.Text);
        Assert.Single(backend.Requests);
    }

    [Fact]
    public async Task StreamAsync_ErrorTurn_EndsWithFailed()
    {
        var backend = FakeScript.Create().Error(new ProviderError.ConnectFailed()).Build();

        var events = await Collect(backend.StreamAsync(Request("s"), CancellationToken.None));

        var failed = Assert.IsType<StreamEvent.Failed>(Assert.Single(events));
        Assert.IsType<ProviderError.ConnectFailed>(failed.Error);
    }

    [Fact]
    public async Task CompleteAsync_StreamTurn_ReturnsSameFinalResponse()
    {
        var streamed = FakeScript.Create().StreamText("a", "b").Build();
        var completed = FakeScript.Create().StreamText("a", "b").Build();

        var events = await Collect(streamed.StreamAsync(Request("s"), CancellationToken.None));
        var r = await completed.CompleteAsync(Request("s"), CancellationToken.None);

        Assert.Equal(((StreamEvent.Completed)events[^1]).Response, r.Value);
    }

    [Fact]
    public async Task Usage_DefaultAndOverride_AreReported()
    {
        var backend = FakeScript.Create()
            .Text("a")
            .Text("b", new Usage(7, 3, 0, 0, null))
            .Build();

        var r1 = await backend.CompleteAsync(Request("1"), CancellationToken.None);
        var r2 = await backend.CompleteAsync(Request("2"), CancellationToken.None);

        Assert.Equal(FakeScript.DefaultUsage, r1.Value.Usage);
        Assert.Equal(new Usage(7, 3, 0, 0, null), r2.Value.Usage);
    }

    [Fact]
    public async Task Responder_ReceivesRequestAndTurnIndex()
    {
        var backend = new FakeModelBackend((request, index) =>
            ScriptedTurn.FromText($"{index}:{request.Messages[^1].Text}"));

        var r1 = await backend.CompleteAsync(Request("a"), CancellationToken.None);
        var r2 = await backend.CompleteAsync(Request("b"), CancellationToken.None);

        Assert.Equal("0:a", r1.Value.Message.Text);
        Assert.Equal("1:b", r2.Value.Message.Text);
    }

    [Fact]
    public async Task CompleteAsync_Cancelled_Throws()
    {
        var backend = FakeScript.Create().Text("a").Build();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => backend.CompleteAsync(Request("x"), cts.Token));
    }

    private static async Task<List<StreamEvent>> Collect(IAsyncEnumerable<StreamEvent> events)
    {
        var list = new List<StreamEvent>();
        await foreach (var e in events)
        {
            list.Add(e);
        }
        return list;
    }

    private static async Task<string[]> PlayIds(FakeModelBackend backend, int turns)
    {
        var ids = new List<string>();
        for (var i = 0; i < turns; i++)
        {
            var r = await backend.CompleteAsync(Request(i.ToString(System.Globalization.CultureInfo.InvariantCulture)), CancellationToken.None);
            ids.AddRange(r.Value.Message.ToolCalls.Select(c => c.Id));
        }
        return [.. ids];
    }

    [Fact]
    public async Task CompleteAsync_ScriptWithIdlessToolCallTurns_AssignsUniqueIds()
    {
        // LTP-009: factory-built turns used to restart numbering at 1 each.
        var backend = FakeScript.Create()
            .Add(ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", "{}")]))
            .Add(ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", "{}"), new FakeToolCall("", "x", "{}")]))
            .ToolCall("write_file", new { path = "a" })
            .Build();

        var ids = await PlayIds(backend, 3);

        Assert.Equal(4, ids.Length);
        Assert.All(ids, id => Assert.False(string.IsNullOrWhiteSpace(id)));
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task CompleteAsync_ResponderWithIdlessToolCallTurns_AssignsUniqueIds()
    {
        var backend = new FakeModelBackend((_, _) => ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", "{}")]));

        var ids = await PlayIds(backend, 2);

        Assert.Equal(2, ids.Length);
        Assert.NotEqual(ids[0], ids[1]);
    }

    [Fact]
    public async Task CompleteAsync_IdlessCall_SkipsExplicitIdsAlreadyUsed()
    {
        var backend = FakeScript.Create()
            .ToolCalls(new FakeToolCall("fake-call-1", "read_file", "{}"))
            .ToolCalls(new FakeToolCall(null, "read_file", "{}"), new FakeToolCall("fake-call-2", "read_file", "{}"))
            .Build();

        var ids = await PlayIds(backend, 2);

        Assert.Equal(["fake-call-1", "fake-call-3", "fake-call-2"], ids);
    }

    [Fact]
    public async Task CompleteAsync_ScriptBuiltTwice_EachBackendStartsAtOne()
    {
        var script = FakeScript.Create().ToolCall("read_file", new { path = "a" });

        var first = await PlayIds(script.Build(), 1);
        var second = await PlayIds(script.Build(), 1);

        Assert.Equal(["fake-call-1"], first);
        Assert.Equal(["fake-call-1"], second);
    }
}

using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Relax;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.ChatCompletions;

/// <summary>Streams from servers that bend the Chat wire (PRV-030; M1-08 review follow-ups).</summary>
public class ChatStreamToleranceTests
{
    private const string Finished = """{"choices":[{"index":0,"delta":{"content":"done"},"finish_reason":"stop"}]}""";

    [Fact]
    public async Task StreamAsync_FinishReasonThenDropBeforeDone_CompletesWithoutCut_PRV030()
    {
        var h = new Harness();
        h.Server.Then(() =>
        {
            var body = new ChunkStream();
            body.Write(ScriptedServer.Sse(Finished));
            body.Fail();
            return HttpReplies.Streamed(body, "text/event-stream");
        });

        var events = await h.Stream(ChatFixtures.Simple());

        Assert.Equal("done", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        Assert.Single(h.Server.Requests);
        Assert.Empty(h.Cuts);
    }

    [Fact]
    public async Task StreamAsync_FinishReasonThenIdleTimeout_CompletesWithoutCut_PRV030()
    {
        var server = new ScriptedServer().Then(() =>
        {
            var body = new ChunkStream(); // never ends: the idle timeout closes it
            body.Write(ScriptedServer.Sse(Finished));
            return HttpReplies.Streamed(body, "text/event-stream");
        });
        var time = new FakeTime();
        var transport = Harness.Transport with { RequestTimeout = TimeSpan.FromSeconds(30) };
        var cuts = new List<CutDiagnosis>();
        var backend = new ChatCompletionsBackend(Harness.NewConnection(), new HttpClient(server), new ChatCompletionsBackendOptions
        {
            Transport = transport,
            Time = time,
            Pacers = new PacerRegistry(transport, time),
            Relax = new RelaxMemory(),
            OnCut = cuts.Add,
        });

        var events = await Harness.Drive(time, Collect(backend));

        Assert.Equal("done", Assert.IsType<StreamEvent.Completed>(events[^1]).Response.Message.Text);
        Assert.Single(server.Requests);
        Assert.Empty(cuts);
    }

    private static async Task<List<StreamEvent>> Collect(ChatCompletionsBackend backend)
    {
        var events = new List<StreamEvent>();
        await foreach (var e in backend.StreamAsync(ChatFixtures.Simple(), CancellationToken.None))
        {
            events.Add(e);
        }
        return events;
    }

    [Fact]
    public async Task StreamAsync_DropWithoutFinishReason_IsStillACut_PRV030()
    {
        var h = new Harness();
        h.Server.Then(() =>
        {
            var body = new ChunkStream();
            body.Write(ScriptedServer.Sse("""{"choices":[{"index":0,"delta":{"content":"half"}}]}"""));
            body.Fail();
            return HttpReplies.Streamed(body, "text/event-stream");
        });
        h.Server.ThenSse(Finished, "[DONE]");

        var events = await h.Stream(ChatFixtures.Simple());

        Assert.IsType<StreamEvent.Completed>(events[^1]);
        Assert.Equal(2, h.Server.Requests.Count);
        Assert.Single(h.Cuts);
    }

    [Fact]
    public void Feed_ToolCallsWithoutIndex_OneCompleteCallPerChunk_BuildsEachCall()
    {
        var acc = new ChatStreamAccumulator();
        var deltas = new List<StreamEvent>();

        acc.Feed("""{"choices":[{"delta":{"tool_calls":[{"id":"call_a","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a\"}"}}]}}]}""", deltas);
        acc.Feed("""{"choices":[{"delta":{"tool_calls":[{"id":"call_b","type":"function","function":{"name":"list_dir","arguments":"{}"}}]}}]}""", deltas);
        acc.Feed("""{"choices":[{"delta":{},"finish_reason":"tool_calls"}]}""", deltas);

        var calls = acc.Build().Value.Message.Parts.OfType<ToolCallPart>().ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Equal(("call_a", "read_file", """{"path":"a"}"""), (calls[0].Id, calls[0].Name, calls[0].ArgumentsJson));
        Assert.Equal(("call_b", "list_dir", "{}"), (calls[1].Id, calls[1].Name, calls[1].ArgumentsJson));
        Assert.Equal([0, 1], deltas.OfType<StreamEvent.ToolCallDelta>().Select(d => d.Index));
    }

    [Fact]
    public void Feed_FullNameRepeatedInEveryChunk_KeepsTheNameOnce()
    {
        var acc = new ChatStreamAccumulator();
        var deltas = new List<StreamEvent>();

        acc.Feed("""{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_a","function":{"name":"read_file","arguments":"{\"pa"}}]}}]}""", deltas);
        acc.Feed("""{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"name":"read_file","arguments":"th\":\"a\"}"}}]}}]}""", deltas);
        acc.Feed("""{"choices":[{"delta":{},"finish_reason":"tool_calls"}]}""", deltas);

        var call = Assert.Single(acc.Build().Value.Message.Parts.OfType<ToolCallPart>());
        Assert.Equal("read_file", call.Name);
        Assert.Equal("""{"path":"a"}""", call.ArgumentsJson);
        Assert.Equal(["read_file", null], deltas.OfType<StreamEvent.ToolCallDelta>().Select(d => d.Name));
    }

    [Fact]
    public void Feed_NamesWithoutIndexAndWithoutId_ContinueTheLastCall()
    {
        var acc = new ChatStreamAccumulator();
        var deltas = new List<StreamEvent>();

        acc.Feed("""{"choices":[{"delta":{"tool_calls":[{"id":"call_a","function":{"name":"read_file","arguments":"{\"path\""}}]}}]}""", deltas);
        acc.Feed("""{"choices":[{"delta":{"tool_calls":[{"function":{"arguments":":\"a\"}"}}]}}]}""", deltas);
        acc.Feed("""{"choices":[{"delta":{},"finish_reason":"tool_calls"}]}""", deltas);

        var call = Assert.Single(acc.Build().Value.Message.Parts.OfType<ToolCallPart>());
        Assert.Equal("""{"path":"a"}""", call.ArgumentsJson);
    }
}

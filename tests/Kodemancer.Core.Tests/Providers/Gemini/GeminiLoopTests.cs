using System.Net;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Agents;
using static Kodemancer.Core.Tests.Providers.Gemini.GeminiFixtures;

namespace Kodemancer.Core.Tests.Providers.Gemini;

/// <summary>The Gemini adapter under the real agent loop and file tools (no network: a scripted server).</summary>
public class GeminiLoopTests
{
    [Fact]
    public async Task AgentLoop_CallWithoutId_MirrorsTheSyntheticIdAndResendsTheSignedThought_PRV058_PRV048_LTP009()
    {
        using var loop = new LoopHarness();
        loop.Write("a.txt", "hello from a");
        var h = new GeminiHarness(time: TimeProvider.System);
        var callWithoutId = ReadCall.Replace("\"id\":\"call_1\",", string.Empty, StringComparison.Ordinal);
        h.Server.ThenJson(HttpStatusCode.OK, Calls(Thought, callWithoutId));
        h.Server.ThenJson(HttpStatusCode.OK, Interaction("completed", null, Thought.Replace("first", "done", StringComparison.Ordinal), Output("a.txt says hello.")));

        var result = await loop.Run(h.Backend);

        Assert.Equal(new LoopOutcome.Final("a.txt says hello."), result.Outcome);
        Assert.Equal(2, h.Server.Requests.Count);
        var input = h.Input(1);
        Assert.Equal(4, input.Length);
        Assert.Equal("""{"type":"user_input","content":[{"type":"text","text":"Do the task."}]}""", input[0]);
        Assert.Equal(Thought, input[1]); // The id is not signed content: the thought goes back as received.
        Assert.Equal("""{"type":"function_call","name":"read_file","arguments":{"path":"a.txt"},"id":"km-synth-1"}""", input[2]);
        Assert.StartsWith("""{"type":"function_result","name":"read_file","call_id":"km-synth-1","result":{"content":[{"type":"text","text":""", input[3], StringComparison.Ordinal);
        Assert.Contains("hello from a", input[3], StringComparison.Ordinal);
        var body = h.Body(1);
        Assert.Equal("You are a careful agent.", body.GetProperty("system_instruction").GetString());
        // The first request's system and tools are the second's, and its input is the second's prefix (PRV-065).
        Assert.Equal(h.Body(0).GetProperty("tools").GetRawText(), body.GetProperty("tools").GetRawText());
        Assert.Equal(h.Input(0), input[..1]);
    }
}

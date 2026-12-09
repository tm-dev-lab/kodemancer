using System.Net;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Agents;
using static Kodemancer.Core.Tests.Providers.Responses.ResponsesFixtures;

namespace Kodemancer.Core.Tests.Providers.Responses;

/// <summary>The Responses adapter under the real agent loop and file tools (no network: a scripted server).</summary>
public class ResponsesLoopTests
{
    [Fact]
    public async Task AgentLoop_CallWithoutCallId_MirrorsTheSyntheticIdAndResendsReasoning_PRV058_PRV033_LTP009()
    {
        using var loop = new LoopHarness();
        loop.Write("a.txt", "hello from a");
        var h = new ResponsesHarness(time: TimeProvider.System);
        h.Server.ThenJson(HttpStatusCode.OK, Completed(Reasoning, ReadCallWithoutId));
        h.Server.ThenJson(HttpStatusCode.OK, Completed(Reasoning.Replace("rs_1", "rs_2", StringComparison.Ordinal), Message("a.txt says hello.")));

        var result = await loop.Run(h.Backend);

        Assert.Equal(new LoopOutcome.Final("a.txt says hello."), result.Outcome);
        Assert.Equal(2, h.Server.Requests.Count);
        var input = h.Body(1).GetProperty("input").EnumerateArray().ToArray();
        var reasoning = Assert.Single(input, i => Type(i) == "reasoning");
        Assert.Equal(Reasoning, reasoning.GetRawText());
        var call = Assert.Single(input, i => Type(i) == "function_call");
        var output = Assert.Single(input, i => Type(i) == "function_call_output");
        Assert.Equal("km-synth-1", call.GetProperty("call_id").GetString());
        Assert.Equal("fc_1", call.GetProperty("id").GetString());
        Assert.Equal("km-synth-1", output.GetProperty("call_id").GetString());
        Assert.Contains("hello from a", output.GetProperty("output").GetString(), StringComparison.Ordinal);
        Assert.True(Array.IndexOf(input, reasoning) < Array.IndexOf(input, call));
        Assert.True(Array.IndexOf(input, call) < Array.IndexOf(input, output));
        Assert.Equal("You are a careful agent.", h.Body(1).GetProperty("instructions").GetString());
    }

    private static string? Type(JsonElement item) => item.TryGetProperty("type", out var t) ? t.GetString() : null;
}

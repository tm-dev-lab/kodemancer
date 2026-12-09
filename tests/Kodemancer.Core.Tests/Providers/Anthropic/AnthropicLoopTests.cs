using System.Net;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tests.Agents;
using static Kodemancer.Core.Tests.Providers.Anthropic.AnthropicFixtures;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

/// <summary>The Anthropic adapter under the real agent loop and file tools (no network: a scripted server).</summary>
public class AnthropicLoopTests
{
    [Fact]
    public async Task AgentLoop_CallWithoutId_MirrorsTheSyntheticIdAndResendsSignedThinking_PRV058_PRV040_LTP009()
    {
        using var loop = new LoopHarness();
        loop.Write("a.txt", "hello from a");
        var h = new AnthropicHarness(time: TimeProvider.System);
        var useWithoutId = ReadUse.Replace("\"id\":\"toolu_1\",", string.Empty, StringComparison.Ordinal);
        h.Server.ThenJson(HttpStatusCode.OK, ToolUses(Thinking, useWithoutId));
        h.Server.ThenJson(HttpStatusCode.OK, Message("end_turn", null, Thinking.Replace("first", "done", StringComparison.Ordinal), TextBlock("a.txt says hello.")));

        var result = await loop.Run(h.Backend);

        Assert.Equal(new LoopOutcome.Final("a.txt says hello."), result.Outcome);
        Assert.Equal(2, h.Server.Requests.Count);
        var body = h.Body(1);
        var messages = body.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(["user", "assistant", "user"], messages.Select(m => m.GetProperty("role").GetString()));
        var assistant = messages[1].GetProperty("content").EnumerateArray().ToArray();
        Assert.Equal(Thinking, assistant[0].GetRawText());
        Assert.Equal("km-synth-1", assistant[1].GetProperty("id").GetString());
        Assert.Equal("""{"path":"a.txt"}""", assistant[1].GetProperty("input").GetRawText());
        var toolResult = messages[2].GetProperty("content")[0];
        Assert.Equal("tool_result", toolResult.GetProperty("type").GetString());
        Assert.Equal("km-synth-1", toolResult.GetProperty("tool_use_id").GetString());
        Assert.Contains("hello from a", toolResult.GetProperty("content").GetString(), StringComparison.Ordinal);
        Assert.Equal("You are a careful agent.", body.GetProperty("system")[0].GetProperty("text").GetString());
        // The first request's system and tools are the second's: the cached prefix holds (PRV-063, LTP-030).
        Assert.Equal(h.Body(0).GetProperty("system").GetRawText(), body.GetProperty("system").GetRawText());
        Assert.Equal(h.Body(0).GetProperty("tools").GetRawText(), body.GetProperty("tools").GetRawText());
        Assert.Equal(Unmarked(h.Body(0).GetProperty("messages")[0]), Unmarked(messages[0]));
    }

    private static string Unmarked(JsonElement message) =>
        message.GetRawText().Replace(",\"cache_control\":{\"type\":\"ephemeral\"}", string.Empty, StringComparison.Ordinal);
}

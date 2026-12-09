using System.Text;
using System.Text.Json;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using static Kodemancer.Core.Tests.Providers.Anthropic.AnthropicFixtures;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

/// <summary>
/// PRV-060: with thinking on, the tool-pending assistant turn must start with a thinking block; when that
/// turn lost its thinking the request goes without <c>thinking</c> (the effort stays).
/// </summary>
public class AnthropicThinkingRequestTests
{
    private static OpaqueProviderItem Item(string raw) => new(ProtocolFamily.AnthropicMessages, raw);

    private static ChatMessage Assistant(params ContentPart[] parts) => new(MessageRole.Assistant, parts);

    private static ChatMessage ThinkingTurn(int n) => Assistant(
        new ToolCallPart($"toolu_{n}", "read_file", """{"path":"a.txt"}"""),
        Item(ThinkingText(n)),
        Item(ReadUse.Replace("toolu_1", $"toolu_{n}", StringComparison.Ordinal)));

    private static string ThinkingText(int n) => Thinking.Replace("first", $"first {n}", StringComparison.Ordinal);

    private static JsonElement Body(AnthropicThinkingStyle style, params ChatMessage[] history)
    {
        var request = new ModelRequest("m", [ChatMessage.User("go"), .. history]) { Effort = Effort.High };
        var bytes = AnthropicRequestWriter.Write(request, new(64000, style, Stream: false)).Value;
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(bytes));
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData(AnthropicThinkingStyle.Adaptive)]
    [InlineData(AnthropicThinkingStyle.Budget)]
    public void Write_ToolPendingTurnRebuilt_SendsNoThinkingButKeepsTheEffort_PRV060(AnthropicThinkingStyle style)
    {
        var body = Body(style,
            ThinkingTurn(1), ChatMessage.ToolResult("toolu_1", "x"),
            ReasoningRelease.Strip(ThinkingTurn(2)), ChatMessage.ToolResult("toolu_2", "x"));

        Assert.False(body.TryGetProperty("thinking", out _));
        Assert.Equal("high", body.GetProperty("output_config").GetProperty("effort").GetString());
    }

    [Fact]
    public void Write_ToolPendingTurnFromAnotherProvider_SendsNoThinking_PRV060()
    {
        var foreign = Assistant(new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""),
            new OpaqueProviderItem(ProtocolFamily.OpenAIResponses, """{"type":"reasoning"}"""));

        var body = Body(AnthropicThinkingStyle.Adaptive, foreign, ChatMessage.ToolResult("call_1", "x"));

        Assert.False(body.TryGetProperty("thinking", out _));
    }

    [Fact]
    public void Write_LatestTurnIntactAfterAnEarlierBreak_KeepsThinkingAndItsSignedBlockFirst_PRV060()
    {
        var body = Body(AnthropicThinkingStyle.Adaptive,
            ReasoningRelease.Strip(ThinkingTurn(1)), ChatMessage.ToolResult("toolu_1", "x"),
            ThinkingTurn(2), ChatMessage.ToolResult("toolu_2", "x"));

        Assert.Equal("adaptive", body.GetProperty("thinking").GetProperty("type").GetString());
        var last = body.GetProperty("messages").EnumerateArray().Last(m => m.GetProperty("role").GetString() == "assistant");
        Assert.Equal(ThinkingText(2), last.GetProperty("content")[0].GetRawText());
    }

    [Fact]
    public void Write_LatestTurnWhereTheModelDidNotThink_KeepsThinkingOn_PRV060()
    {
        var plain = Assistant(new ToolCallPart("toolu_1", "read_file", """{"path":"a.txt"}"""), Item(ReadUse));

        var body = Body(AnthropicThinkingStyle.Adaptive, plain, ChatMessage.ToolResult("toolu_1", "x"));

        Assert.True(body.TryGetProperty("thinking", out _));
    }

    [Fact]
    public void Write_BrokenTurnFollowedByANewUserMessage_KeepsThinkingOn_PRV060()
    {
        var body = Body(AnthropicThinkingStyle.Adaptive,
            ReasoningRelease.Strip(ThinkingTurn(1)), ChatMessage.ToolResult("toolu_1", "x"),
            Assistant(new TextPart("Done.")), ChatMessage.User("next"));

        Assert.True(body.TryGetProperty("thinking", out _));
    }
}

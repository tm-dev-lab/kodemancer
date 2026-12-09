using System.Text;
using System.Text.Json;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using static Kodemancer.Core.Tests.Providers.Anthropic.AnthropicFixtures;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

/// <summary>How stored assistant blocks go back: verbatim, mirrored, or with signed reasoning dropped validly.</summary>
public class AnthropicReplayTests
{
    private static readonly AnthropicRequestWriter.Settings Plain = new(32000, AnthropicThinkingStyle.Adaptive, Stream: false);

    private static OpaqueProviderItem Item(string raw) => new(ProtocolFamily.AnthropicMessages, raw);

    private static ChatMessage Assistant(params ContentPart[] parts) => new(MessageRole.Assistant, parts);

    /// <summary>The content blocks of each assistant message in the written body.</summary>
    private static string[][] AssistantBlocks(params ChatMessage[] messages)
    {
        var bytes = AnthropicRequestWriter.Write(new ModelRequest("m", [ChatMessage.User("go"), .. messages]), Plain).Value;
        using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(bytes));
        return doc.RootElement.GetProperty("messages").EnumerateArray()
            .Where(m => m.GetProperty("role").GetString() == "assistant")
            .Select(m => m.GetProperty("content").EnumerateArray().Select(b => b.GetRawText()).ToArray())
            .ToArray();
    }

    private static ChatMessage ThinkingTurn(int n, string? id = null) => Assistant(
        new ToolCallPart(id ?? $"toolu_{n}", "read_file", """{"path":"a.txt"}"""),
        Item(Thinking.Replace("first", $"first {n}", StringComparison.Ordinal)),
        Item(ReadUse.Replace("toolu_1", $"toolu_{n}", StringComparison.Ordinal)));

    private static string ThinkingText(int n) => Thinking.Replace("first", $"first {n}", StringComparison.Ordinal);

    [Fact]
    public void Write_StoredTurn_IsResentVerbatimWithSignatureAndRedactedThinking_PRV040()
    {
        var turn = Assistant(new TextPart("Let me look."), new ToolCallPart("toolu_1", "read_file", """{"path":"a.txt"}"""),
            Item(Thinking), Item(Redacted), Item(TextBlock("Let me look.")), Item(ReadUse));

        var blocks = Assert.Single(AssistantBlocks(turn, ChatMessage.ToolResult("toolu_1", "x")));

        Assert.Equal([Thinking, Redacted, TextBlock("Let me look."), ReadUse], blocks);
    }

    [Fact]
    public void Write_SyntheticIdFilledByTheLoop_IsMirroredAndThinkingStays_PRV058()
    {
        var withoutId = ReadUse.Replace("\"id\":\"toolu_1\",", "\"id\":\"\",", StringComparison.Ordinal);
        var turn = Assistant(new ToolCallPart("km-synth-1", "read_file", """{"path":"a.txt"}"""), Item(Thinking), Item(withoutId));

        var blocks = Assert.Single(AssistantBlocks(turn, ChatMessage.ToolResult("km-synth-1", "x")));

        Assert.Equal(Thinking, blocks[0]);
        Assert.Equal("""{"type":"tool_use","id":"km-synth-1","name":"read_file","input":{"path":"a.txt"}}""", blocks[1]);
    }

    [Fact]
    public void Write_RewrittenCallInput_UpdatesTheBlockAndDropsThatTurnsThinking_PRV059()
    {
        var turn = Assistant(new ToolCallPart("toolu_1", "read_file", """{"path":"b.txt"}"""), Item(Thinking), Item(Redacted), Item(ReadUse));

        var blocks = Assert.Single(AssistantBlocks(turn, ChatMessage.ToolResult("toolu_1", "x")));

        Assert.Equal(["""{"type":"tool_use","id":"toolu_1","name":"read_file","input":{"path":"b.txt"}}"""], blocks);
    }

    [Fact]
    public void Write_ReleasedTurn_GoesWithoutThinkingAndSoDoesEveryEarlierTurn_PRV060_LTP027()
    {
        // Turn 2 lost its blocks (the loop's ReasoningRelease); turns 1 and 3 still hold theirs.
        var released = ReasoningRelease.Strip(ThinkingTurn(2));

        var blocks = AssistantBlocks(
            ThinkingTurn(1), ChatMessage.ToolResult("toolu_1", "x"),
            released, ChatMessage.ToolResult("toolu_2", "x"),
            ThinkingTurn(3), ChatMessage.ToolResult("toolu_3", "x"));

        // Removed blocks form a leading run (1 and 2); the newest turn keeps its signed reasoning.
        Assert.DoesNotContain(blocks[0], b => b.Contains("thinking", StringComparison.Ordinal));
        Assert.Equal(["""{"type":"tool_use","id":"toolu_2","name":"read_file","input":{"path":"a.txt"}}"""], blocks[1]);
        Assert.Equal(ThinkingText(3), blocks[2][0]);
    }

    [Fact]
    public void Write_LatestTurnReleased_DropsTheEarlierThinkingToo_PRV060()
    {
        // Dropping thinking only before the newest break keeps the rule stable as turns are appended:
        // the same history yields the same blocks whether or not a later turn follows.
        var blocks = AssistantBlocks(
            ThinkingTurn(1), ChatMessage.ToolResult("toolu_1", "x"),
            ReasoningRelease.Strip(ThinkingTurn(2)), ChatMessage.ToolResult("toolu_2", "x"));

        Assert.Equal(["""{"type":"tool_use","id":"toolu_1","name":"read_file","input":{"path":"a.txt"}}"""], blocks[0]);
        Assert.Single(blocks[1]);
    }

    [Fact]
    public void Write_StoredBlocksThatNoLongerDescribeTheMessage_AreRebuilt_PRV040()
    {
        var changedText = Assistant(new TextPart("edited"), Item(Thinking), Item(TextBlock("original")));
        var otherFamily = Assistant(new TextPart("x"), new OpaqueProviderItem(ProtocolFamily.OpenAIResponses, "{}"), Item(TextBlock("x")));

        Assert.Equal([TextBlock("edited")], Assert.Single(AssistantBlocks(changedText)));
        Assert.Equal([TextBlock("x")], Assert.Single(AssistantBlocks(otherFamily)));
    }

    [Fact]
    public void Write_RebuiltCallWithInvalidArguments_SendsAnEmptyObject_PRV040()
    {
        var turn = Assistant(new TextPart("hm"), new ToolCallPart("t1", "read_file", "{not json"));

        var blocks = Assert.Single(AssistantBlocks(turn, ChatMessage.ToolResult("t1", "x")));

        Assert.Equal([TextBlock("hm"), """{"type":"tool_use","id":"t1","name":"read_file","input":{}}"""], blocks);
    }

    [Fact]
    public void Write_CallArgumentsWithDuplicateKeys_SendAnEmptyObjectWithoutThrowing_PRV040()
    {
        var turn = Assistant(new ToolCallPart("t1", "read_file", """{"path":"a","path":"b"}"""));

        var blocks = Assert.Single(AssistantBlocks(turn, ChatMessage.ToolResult("t1", "x")));

        Assert.Equal(["""{"type":"tool_use","id":"t1","name":"read_file","input":{}}"""], blocks);
    }

    [Fact]
    public void Write_EmptyStoredTextBlock_IsFilteredAndServerBlocksStay_PRV040_PRV044()
    {
        var server = """{"type":"server_tool_use","id":"srvtoolu_1","name":"web_search","input":{"query":"x"}}""";
        var result = """{"type":"web_search_tool_result","tool_use_id":"srvtoolu_1","content":{"type":"web_search_tool_result_error","error_code":"max_uses_exceeded"}}""";
        var turn = Assistant(new TextPart("Found."), Item(TextBlock("")), Item(server), Item(result), Item(TextBlock("Found.")));

        Assert.Equal([server, result, TextBlock("Found.")], Assert.Single(AssistantBlocks(turn)));
    }
}

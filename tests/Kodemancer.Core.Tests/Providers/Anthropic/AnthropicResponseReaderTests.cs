using System.Text;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using static Kodemancer.Core.Tests.Providers.Anthropic.AnthropicFixtures;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

public class AnthropicResponseReaderTests
{
    private static Result<ModelResponse, ProviderError> Parse(string json, bool responseJson = false) =>
        AnthropicResponseReader.Parse(Encoding.UTF8.GetBytes(json), responseJson);

    private static ProviderCode Code(string code) => ProviderCode.TryCreate(code)!;

    [Fact]
    public void Parse_ThinkingAndCall_KeepsEveryBlockAsAnOpaqueItem_PRV040_PRV041()
    {
        var response = Parse(ThinkingCallBody()).Value;

        Assert.Equal(StopReason.ToolCalls, response.StopReason);
        Assert.Equal(new ToolCallPart("toolu_1", "read_file", """{"path":"a.txt"}"""), Assert.Single(response.Message.ToolCalls));
        Assert.Equal([Thinking, ReadUse], response.Message.ProviderItems.Select(i => i.RawJson));
        Assert.All(response.Message.ProviderItems, i => Assert.Equal(ProtocolFamily.AnthropicMessages, i.Family));
        Assert.Equal("", response.Message.Text);
    }

    [Fact]
    public void Parse_TextBlocks_JoinAdjacentAndSeparateByParagraphAcrossOtherBlocks_PRV041()
    {
        var body = Message("end_turn", null, TextBlock("Hello, "), TextBlock("world."), TextBlock(""), Thinking, TextBlock("Next."));

        Assert.Equal("Hello, world.\n\nNext.", Parse(body).Value.Message.Text);
    }

    [Theory]
    [InlineData("null", "{}")]
    [InlineData("\"not an object\"", "\"not an object\"")]
    [InlineData("[1,2]", "[1,2]")]
    [InlineData("{\"p\":1,\"p\":2}", "{\"p\":1,\"p\":2}")]
    public void Parse_ToolUseInput_NullIsEmptyObjectAndMalformedStaysData_PRV041(string input, string arguments)
    {
        var body = ToolUses($$$"""{"type":"tool_use","id":"t1","name":"read_file","input":{{{input}}}}""");

        Assert.Equal(arguments, Assert.Single(Parse(body).Value.Message.ToolCalls).ArgumentsJson);
    }

    [Fact]
    public void Parse_ToolUseWithoutId_LeavesTheIdEmptyForTheLoop_LTP009()
    {
        var body = ToolUses("""{"type":"tool_use","name":"read_file","input":{}}""");

        Assert.Equal(string.Empty, Assert.Single(Parse(body).Value.Message.ToolCalls).Id);
    }

    [Theory]
    [InlineData("end_turn", StopReason.EndTurn)]
    [InlineData("stop_sequence", StopReason.EndTurn)]
    [InlineData("max_tokens", StopReason.MaxTokens)]
    [InlineData("model_context_window_exceeded", StopReason.MaxTokens)]
    [InlineData("refusal", StopReason.ContentFilter)]
    public void Parse_StopReasons_MapToTypedFinish_PRV041_PRV072(string stop, StopReason expected)
    {
        Assert.Equal(expected, Parse(Message(stop, null, TextBlock("partial"))).Value.StopReason);
    }

    [Fact]
    public void Parse_RefusalWithoutOutput_IsIncompleteRefusal_PRV041()
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Incomplete, Code("refusal")), Parse(Message("refusal", null)).Error);
    }

    [Fact]
    public void Parse_NoTextNoCalls_IsEmpty_PRV011()
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Empty), Parse(Message("end_turn", null, TextBlock(""), Thinking)).Error);
    }

    [Fact]
    public void Parse_Usage_SumsDisjointInputsAndKeepsCacheReadAndWrite_PRV046_PRV066()
    {
        var usage = """{"input_tokens":100,"cache_creation_input_tokens":20,"cache_read_input_tokens":300,"output_tokens":40,"output_tokens_details":{"thinking_tokens":25},"server_tool_use":{"web_search_requests":2}}""";

        var response = Parse(Message("end_turn", usage, TextBlock("ok"))).Value;

        Assert.Equal(new Usage(420, 40, 300, 25, 20), response.Usage);
        Assert.Equal(2, response.WebSearchCalls);
    }

    [Fact]
    public void Parse_ReasoningTokensFallback_IsRead_PRV046()
    {
        var usage = """{"input_tokens":1,"output_tokens":9,"output_tokens_details":{"reasoning_tokens":4}}""";

        Assert.Equal(4u, Parse(Message("end_turn", usage, TextBlock("ok"))).Value.Usage!.ReasoningTokens);
    }

    [Fact]
    public void Parse_ErrorBody_IsProviderErrorAndOverflowWordingMaps_PRV012_PRV027()
    {
        var overloaded = Parse("""{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""").Error;
        var overflow = Parse("""{"type":"error","error":{"type":"invalid_request_error","message":"prompt is too long: 210000 tokens > 200000 maximum"}}""").Error;

        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.ProviderError, Code("overloaded_error")), overloaded);
        Assert.True(ContextOverflow.Is(overflow));
    }

    [Fact]
    public void Parse_NotJson_IsInvalidJsonWithoutText_PRV054()
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.InvalidJson), Parse("<html>oops</html>").Error);
    }

    [Theory]
    [InlineData("```json\n{\"a\":1}\n```", "{\"a\":1}")]
    [InlineData("```\n{\"a\":1}\n```", "{\"a\":1}")]
    [InlineData("{\"a\":1}", "{\"a\":1}")]
    [InlineData("```python\nx\n```", "```python\nx\n```")]
    public void Parse_JsonMode_StripsTheFence_PRV041(string text, string expected)
    {
        Assert.Equal(expected, Parse(Message("end_turn", null, TextBlock(text)), responseJson: true).Value.Message.Text);
    }

    [Fact]
    public void Parse_LayoutDiffersFromCanonical_StoresTheSameValuesCompactly_PRV040()
    {
        var spaced = """{ "type" : "thinking", "thinking" : "Read the file first.", "signature" : "EqQBCkYIBRgC+sig\/nature==" }""";

        var item = Assert.Single(Parse(Message("end_turn", null, spaced, TextBlock("x"))).Value.Message.ProviderItems, i => i.RawJson.Contains("thinking", StringComparison.Ordinal));

        Assert.Equal(Thinking, item.RawJson);
    }
}

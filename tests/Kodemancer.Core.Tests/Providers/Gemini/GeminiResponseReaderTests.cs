using System.Text;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Gemini;
using static Kodemancer.Core.Tests.Providers.Gemini.GeminiFixtures;

namespace Kodemancer.Core.Tests.Providers.Gemini;

public class GeminiResponseReaderTests
{
    private static Result<ModelResponse, ProviderError> Parse(string body) => GeminiResponseReader.Parse(Encoding.UTF8.GetBytes(body));

    private static ProviderCode Code(string code) => ProviderCode.TryCreate(code)!;

    [Fact]
    public void Parse_ThoughtAndCall_KeepsTheSignedStepsAndMapsUsage_PRV048_PRV050()
    {
        var response = Parse(ThoughtCallBody()).Value;

        Assert.Equal(StopReason.ToolCalls, response.StopReason);
        Assert.Equal(new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""), Assert.Single(response.Message.ToolCalls));
        Assert.Equal([Thought, ReadCall], response.Message.ProviderItems.Select(i => i.RawJson));
        Assert.All(response.Message.ProviderItems, i => Assert.Equal(ProtocolFamily.Gemini, i.Family));
        // prompt = input + tool use; completion = output + thought; cached and reasoning as reported.
        Assert.Equal(new Usage(105, 30, 40, 10, null), response.Usage);
    }

    [Fact]
    public void Parse_Outputs_AreOneTextEachJoinedWithAParagraphBreak_PRV050()
    {
        var split = """{"type":"model_output","content":[{"type":"text","text":"Hel"},{"type":"text","text":"lo"}]}""";

        var response = Parse(Interaction("completed", null, split, Output(""), Output("World"))).Value;

        Assert.Equal("Hello\n\nWorld", response.Message.Text);
        Assert.Equal(StopReason.EndTurn, response.StopReason);
        Assert.Equal([split, Output("World")], response.Message.ProviderItems.Select(i => i.RawJson)); // PRV-048: empty output filtered.
    }

    [Theory]
    [InlineData("null", "{}")]
    [InlineData("\"{\\\"a\\\":1}\"", "{\"a\":1}")]
    [InlineData("{ \"a\" : [1, 2] }", "{\"a\":[1,2]}")]
    [InlineData("{\"a\":1,\"a\":2}", "{\"a\":1,\"a\":2}")]
    public void Parse_CallArguments_NullStringObjectOrDuplicateKeys_StayData_PRV050(string arguments, string expected)
    {
        var call = $$$"""{"type":"function_call","id":"c","name":"f","arguments":{{{arguments}}}}""";

        Assert.Equal(expected, Assert.Single(Parse(Calls(call)).Value.Message.ToolCalls).ArgumentsJson);
    }

    [Fact]
    public void Parse_CallWithoutIdOrArguments_LeavesTheIdForTheLoop_LTP009()
    {
        var call = Assert.Single(Parse(Calls("""{"type":"function_call","name":"f"}""")).Value.Message.ToolCalls);

        Assert.Equal(new ToolCallPart(string.Empty, "f", "{}"), call);
    }

    [Theory]
    [InlineData("requires_action", StopReason.EndTurn)]
    [InlineData("incomplete", StopReason.MaxTokens)]
    public void Parse_AcceptedStatusesWithText_MapTheFinish_PRV050(string status, StopReason stop)
    {
        Assert.Equal(stop, Parse(Interaction(status, null, Output("x"))).Value.StopReason);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("in_progress")]
    public void Parse_OtherStatus_IsUnsupportedStatus_PRV050(string status)
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.UnsupportedStatus, Code(status)), Parse(Interaction(status, null, Output("x"))).Error);
    }

    [Fact]
    public void Parse_NoTextAndNoCall_IsIncompleteOnIncompleteElseEmpty_PRV050()
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Incomplete, Code("max_output_tokens")), Parse(Interaction("incomplete", null, Thought)).Error);
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Empty), Parse(Interaction("completed", null, Output(""))).Error);
    }

    [Fact]
    public void Parse_MissingStatus_ReadsAsCompleted()
    {
        Assert.Equal("ok", Parse("""{"outputs":[{"type":"model_output","content":[{"type":"text","text":"ok"}]}]}""").Value.Message.Text);
    }

    [Fact]
    public void Parse_StepsFieldAndUntypedSteps_AreReadAndDropped_PRV052()
    {
        var response = Parse("""{"status":"completed","steps":[{"content":[]},{"type":"model_output","content":[{"type":"text","text":"ok"}]}]}""").Value;

        Assert.Equal([Output("ok")], response.Message.ProviderItems.Select(i => i.RawJson));
    }

    [Fact]
    public void Parse_UnsignedThoughtAndUnsignedInternalStep_AreNotStored_PRV048()
    {
        var unsigned = """{"type":"thought","signature":"","summary":[]}""";
        var internalCall = """{"type":"code_execution_call","id":"x","arguments":{"code":"1"}}""";

        var response = Parse(Interaction("completed", null, unsigned, internalCall, Output("ok"))).Value;

        Assert.Equal([Output("ok")], response.Message.ProviderItems.Select(i => i.RawJson));
    }

    [Fact]
    public void Parse_SearchCalls_CountTheirQueriesWithAMinimumOfOne_PRV051()
    {
        var two = """{"type":"google_search_call","id":"g1","arguments":{"queries":["a","b"]},"signature":"s1"}""";
        var none = """{"type":"google_search_call","id":"g2","arguments":{}}""";

        var response = Parse(Interaction("completed", null, two, none, Output("Found."))).Value;

        Assert.Equal(3, response.WebSearchCalls);
        Assert.Equal([two, Output("Found.")], response.Message.ProviderItems.Select(i => i.RawJson));
    }

    [Fact]
    public void Parse_ErrorInA200Body_IsAProviderErrorOrThrottledOrLimit_PRV012_PRV019_PRV023()
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.ProviderError, Code("internal")),
            Parse("""{"error":{"code":"internal","message":"boom"}}""").Error);
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Throttled, Code("model_overloaded")),
            Parse("""{"error":{"code":"Model_Overloaded","message":"busy"}}""").Error);
        Assert.Equal(new ProviderError.Limit(LimitKind.DailyQuota), Parse("""{"error":{"code":"quota_exceeded","message":"daily"}}""").Error);
    }

    [Fact]
    public void Parse_OverflowWordingInA200Error_MapsToTheContextCode_PRV027()
    {
        var error = Parse("""{"error":{"code":"invalid_request","message":"The input token count exceeds the maximum number of tokens allowed"}}""").Error;

        Assert.True(ContextOverflow.Is(error));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1]")]
    public void Parse_NotAnInteraction_IsInvalidJsonWithoutRemoteText_PRV054(string body)
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.InvalidJson), Parse(body).Error);
    }

    [Fact]
    public void ParseUsage_HugeValues_Saturate_PRV066()
    {
        var usage = Parse(Interaction("completed", """{"total_input_tokens":99999999999,"total_tool_use_tokens":99999999999,"total_output_tokens":1}""", Output("x"))).Value.Usage;

        Assert.Equal(new Usage(uint.MaxValue, 1, 0, 0, null), usage);
    }
}

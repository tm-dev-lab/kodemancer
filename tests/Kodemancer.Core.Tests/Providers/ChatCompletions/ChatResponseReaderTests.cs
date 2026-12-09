using System.Text;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;

namespace Kodemancer.Core.Tests.Providers.ChatCompletions;

public class ChatResponseReaderTests
{
    private static Result<ModelResponse, ProviderError> Parse(string json) => ChatResponseReader.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void Parse_ToolCallsUsageAndFinish_MapsToCanonical_PRV029()
    {
        var json = """
            {"choices":[{"message":{"role":"assistant","content":null,"tool_calls":[
              {"id":"call_a","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a\"}"}},
              {"id":"call_b","type":"function","function":{"name":"list_dir","arguments":"{}"}}]},
              "finish_reason":"tool_calls"}],
             "usage":{"prompt_tokens":100,"completion_tokens":20,"prompt_tokens_details":{"cached_tokens":64},"completion_tokens_details":{"reasoning_tokens":8}}}
            """;

        var response = Parse(json).Value;

        Assert.Equal(StopReason.ToolCalls, response.StopReason);
        Assert.Equal(new Usage(100, 20, 64, 8, null), response.Usage);
        Assert.Equal("", response.Message.Text);
        Assert.Equal(
            [new ToolCallPart("call_a", "read_file", """{"path":"a"}"""), new ToolCallPart("call_b", "list_dir", "{}")],
            response.Message.ToolCalls);
    }

    [Fact]
    public void Parse_ArgumentsAsObject_AreSerializedText_PRV002()
    {
        var json = """{"choices":[{"message":{"tool_calls":[{"id":"c","function":{"name":"t","arguments":{"path":"a"}}}]},"finish_reason":"tool_calls"}]}""";

        Assert.Equal("""{"path":"a"}""", Parse(json).Value.Message.ToolCalls[0].ArgumentsJson);
    }

    [Fact]
    public void Parse_MalformedArguments_StayTextNotError()
    {
        var json = """{"choices":[{"message":{"tool_calls":[{"id":"c","function":{"name":"t","arguments":"{\"path\": "}}]},"finish_reason":"tool_calls"}]}""";

        Assert.Equal("{\"path\": ", Parse(json).Value.Message.ToolCalls[0].ArgumentsJson);
    }

    [Fact]
    public void Parse_MissingToolCallId_KeepsEmptyIdForTheLoop_LTP009()
    {
        var json = """{"choices":[{"message":{"tool_calls":[{"function":{"name":"t","arguments":"{}"}}]}}]}""";

        var response = Parse(json).Value;

        Assert.Equal("", response.Message.ToolCalls[0].Id);
        Assert.Equal(StopReason.ToolCalls, response.StopReason);
    }

    [Theory]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"id":"x"}""")]
    [InlineData("""{"choices":[{"message":{"content":null},"finish_reason":"stop"}]}""")]
    [InlineData("""{"choices":[{"message":{"content":""},"finish_reason":"length"}]}""")]
    public void Parse_NoChoiceOrNothingInIt_IsEmpty_PRV011(string json)
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Empty), Parse(json).Error);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Parse_NotTheExpectedJson_IsInvalidJson(string body)
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.InvalidJson), Parse(body).Error);
    }

    [Fact]
    public void Parse_ErrorInside200_IsProviderErrorWithSanitizedCode_PRV012()
    {
        var error = Parse("""{"error":{"message":"boom","code":"Server_Error"}}""").Error;

        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.ProviderError, ProviderCode.TryCreate("server_error")), error);
    }

    [Fact]
    public void Parse_ThrottleCodeInside200_IsThrottled_PRV019()
    {
        var error = Parse("""{"error":{"message":"busy","code":"no_capacity"}}""").Error;

        Assert.IsType<ProviderError.BadResponse>(error);
        Assert.Equal(BadResponseKind.Throttled, ((ProviderError.BadResponse)error).Kind);
    }

    [Fact]
    public void Parse_InsufficientQuotaInside200_IsBillingLimit_PRV023()
    {
        Assert.Equal(new ProviderError.Limit(LimitKind.Billing), Parse("""{"error":{"code":"insufficient_quota"}}""").Error);
    }

    [Theory]
    [InlineData("This model's maximum context length is 8192 tokens.")]
    [InlineData("prompt is too long: 210000 tokens > 200000 maximum")]
    [InlineData("the input length exceeds the context length")]
    public void Parse_OverflowWordingInside200_GetsContextLengthCode_PRV027(string message)
    {
        var error = Parse($$$"""{"error":{"message":"{{{message}}}","type":"invalid_request_error"}}""").Error;

        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.ProviderError, ProviderCode.TryCreate("context_length_exceeded")), error);
    }

    [Fact]
    public void Parse_NullError_IsNotAnError_PRV012()
    {
        Assert.True(Parse("""{"error":null,"choices":[{"message":{"content":"ok"},"finish_reason":"stop"}]}""").IsSuccess);
    }

    [Fact]
    public void Parse_ContentAsTextPartsArray_IsConcatenated()
    {
        var response = Parse("""{"choices":[{"message":{"content":[{"type":"text","text":"a"},{"type":"text","text":"b"}]},"finish_reason":"stop"}]}""").Value;

        Assert.Equal("ab", response.Message.Text);
    }

    [Fact]
    public void Parse_ReasoningContent_IsNotPartOfTheMessage()
    {
        var response = Parse("""{"choices":[{"message":{"content":"x","reasoning_content":"thinking"},"finish_reason":"stop"}]}""").Value;

        Assert.Equal([new TextPart("x")], response.Message.Parts);
    }

    [Fact]
    public void ParseUsage_DeepSeekCacheHit_IsCached_PRV066()
    {
        var usage = Parse("""{"choices":[{"message":{"content":"x"}}],"usage":{"prompt_tokens":50,"completion_tokens":5,"prompt_cache_hit_tokens":40,"prompt_cache_miss_tokens":10}}""").Value.Usage;

        Assert.Equal(new Usage(50, 5, 40, 0, null), usage);
    }

    [Fact]
    public void ParseUsage_HugeValues_SaturateToU32_PRV029()
    {
        var usage = Parse("""{"choices":[{"message":{"content":"x"}}],"usage":{"prompt_tokens":99999999999,"completion_tokens":1}}""").Value.Usage;

        Assert.Equal(uint.MaxValue, usage!.PromptTokens);
    }

    [Theory]
    [InlineData("stop", StopReason.EndTurn)]
    [InlineData("end_turn", StopReason.EndTurn)]
    [InlineData("length", StopReason.MaxTokens)]
    [InlineData("model_context_window_exceeded", StopReason.MaxTokens)]
    [InlineData("tool_calls", StopReason.ToolCalls)]
    [InlineData("function_call", StopReason.ToolCalls)]
    [InlineData("content_filter", StopReason.ContentFilter)]
    [InlineData("weird", StopReason.Other)]
    public void MapFinish_ProviderReasons_Normalize_PRV072(string finish, StopReason expected)
    {
        Assert.Equal(expected, ChatResponseReader.MapFinish(finish, hasToolCalls: false));
    }
}

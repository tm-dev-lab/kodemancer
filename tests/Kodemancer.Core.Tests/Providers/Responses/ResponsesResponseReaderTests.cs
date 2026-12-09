using System.Text;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Responses;
using static Kodemancer.Core.Tests.Providers.Responses.ResponsesFixtures;

namespace Kodemancer.Core.Tests.Providers.Responses;

public class ResponsesResponseReaderTests
{
    private static Result<ModelResponse, ProviderError> Parse(string json) => ResponsesResponseReader.Parse(Encoding.UTF8.GetBytes(json));

    private static ProviderCode Code(string code) => ProviderCode.TryCreate(code)!;

    [Fact]
    public void Parse_ReasoningCallAndMessage_KeepsEveryItemOpaqueInOrder_PRV034_PRV033()
    {
        var response = Parse(Completed(Reasoning, Message("Let me look."), ReadCall)).Value;

        Assert.Equal(StopReason.ToolCalls, response.StopReason);
        Assert.Equal(
            [
                new TextPart("Let me look."),
                new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""),
                new OpaqueProviderItem(ProtocolFamily.OpenAIResponses, Reasoning),
                new OpaqueProviderItem(ProtocolFamily.OpenAIResponses, Message("Let me look.")),
                new OpaqueProviderItem(ProtocolFamily.OpenAIResponses, ReadCall),
            ],
            response.Message.Parts);
        Assert.Equal(new Usage(100, 20, 64, 8, null), response.Usage);
    }

    [Fact]
    public void Parse_CallWithoutCallId_HasAnEmptyIdForTheLoop_PRV058()
    {
        var call = Parse(Completed(ReadCallWithoutId)).Value.Message.ToolCalls.Single();

        Assert.Equal("", call.Id);
    }

    [Theory]
    [InlineData("""{"type":"function_call","call_id":"c","name":"f","arguments":{"a":1}}""", """{"a":1}""")]
    [InlineData("""{"type":"function_call","call_id":"c","name":"f","arguments":null}""", "")]
    [InlineData("""{"type":"function_call","call_id":"c","name":"f"}""", "")]
    public void Parse_NonStringArguments_AreNormalizedInCallAndStoredItem_PRV033(string item, string expected)
    {
        var message = Parse(Completed(item)).Value.Message;

        Assert.Equal(expected, message.ToolCalls.Single().ArgumentsJson);
        using var stored = System.Text.Json.JsonDocument.Parse(message.ProviderItems.Single().RawJson);
        Assert.Equal(expected, stored.RootElement.GetProperty("arguments").GetString());
    }

    [Fact]
    public void Parse_CallItemThatCannotBeNormalized_IsKeptAsReceivedWithoutThrowing()
    {
        var item = """{"type":"function_call","call_id":"c","call_id":"c","name":"f","arguments":{"a":1}}""";

        var message = Parse(Completed(item)).Value.Message;

        Assert.Equal("""{"a":1}""", message.ToolCalls.Single().ArgumentsJson);
        Assert.Equal(item, message.ProviderItems.Single().RawJson);
    }

    [Fact]
    public void Parse_MalformedArguments_StayTextForTheModel()
    {
        var item = """{"type":"function_call","call_id":"c","name":"f","arguments":"{\"a\":"}""";

        Assert.Equal("{\"a\":", Parse(Completed(item)).Value.Message.ToolCalls.Single().ArgumentsJson);
    }

    [Fact]
    public void Parse_DistinctMessages_AreJoinedWithOneBlankLine_PRV034()
    {
        var text = Parse(Completed(Message("```\ncode\n```\n  ", "m1"), Message("\n\nAfter.", "m2"))).Value.Message.Text;

        Assert.Equal("```\ncode\n```\n\nAfter.", text);
    }

    [Fact]
    public void Parse_Refusal_IsTheMessageText_PRV034()
    {
        var refusal = """{"type":"message","role":"assistant","content":[{"type":"refusal","refusal":"I can't help with that."}]}""";

        var response = Parse(Completed(refusal)).Value;

        Assert.Equal("I can't help with that.", response.Message.Text);
        Assert.Equal(StopReason.EndTurn, response.StopReason);
    }

    [Fact]
    public void Parse_IncompleteForMaxOutputTokens_IsTruncatedSuccess_PRV034()
    {
        var response = Parse(Response("incomplete", "max_output_tokens", UsageJson, Message("partial"))).Value;

        Assert.Equal(StopReason.MaxTokens, response.StopReason);
        Assert.Equal("partial", response.Message.Text);
    }

    [Fact]
    public void Parse_IncompleteWithCalls_FinishesAsToolCalls_PRV034()
    {
        Assert.Equal(StopReason.ToolCalls, Parse(Response("incomplete", "max_output_tokens", null, ReadCall)).Value.StopReason);
    }

    [Theory]
    [InlineData("content_filter", BadResponseKind.Incomplete)]
    [InlineData("no_capacity", BadResponseKind.Throttled)]
    public void Parse_IncompleteForOtherReasons_IsABadResponse_PRV034_PRV019(string reason, BadResponseKind kind)
    {
        Assert.Equal(new ProviderError.BadResponse(kind, Code(reason)), Parse(Response("incomplete", reason, null, Message("x"))).Error);
    }

    [Fact]
    public void Parse_UnknownStatus_IsUnsupportedStatus_PRV034()
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.UnsupportedStatus, Code("in_progress")),
            Parse(Response("in_progress", null, null, Message("x"))).Error);
    }

    [Fact]
    public void Parse_OnlyReasoning_IsEmpty_PRV034()
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.Empty), Parse(Response("incomplete", "max_output_tokens", null, Reasoning)).Error);
    }

    [Fact]
    public void Parse_WebSearchCalls_AreCountedAndNotStored_PRV033_PRV034()
    {
        var response = Parse(Completed("""{"id":"ws_1","type":"web_search_call","status":"completed"}""", Message("Found."))).Value;

        Assert.Equal(1, response.WebSearchCalls);
        Assert.DoesNotContain(response.Message.ProviderItems, i => i.RawJson.Contains("web_search_call", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_ErrorInBody_IsProviderErrorAndOverflowIsMapped_PRV012_PRV027()
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.ProviderError, Code("server_error")),
            Parse("""{"status":"failed","error":{"code":"server_error","message":"boom"}}""").Error);
        Assert.True(ContextOverflow.Is(Parse("""{"status":"failed","error":{"code":"x","message":"Your input exceeds the context window of this model."}}""").Error));
        Assert.Equal(new ProviderError.Limit(LimitKind.Billing), Parse("""{"error":{"code":"insufficient_quota"}}""").Error);
    }

    [Fact]
    public void Parse_NotJson_IsInvalidJson()
    {
        Assert.Equal(new ProviderError.BadResponse(BadResponseKind.InvalidJson), Parse("<html>").Error);
    }

    [Fact]
    public void Parse_MissingUsageAndStatus_AreTolerated()
    {
        var response = Parse("""{"output":[{"type":"message","content":[{"type":"output_text","text":"ok"}]}]}""").Value;

        Assert.Null(response.Usage);
        Assert.Equal("ok", response.Message.Text);
    }

    [Fact]
    public void ResponseDebugText_HidesEncryptedContent_PRV007()
    {
        var response = Parse(Completed(Reasoning, Message("ok"))).Value;

        Assert.DoesNotContain(Encrypted, response.ToString(), StringComparison.Ordinal);
    }
}

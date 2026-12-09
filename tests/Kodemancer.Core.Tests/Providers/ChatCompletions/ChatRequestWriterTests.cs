using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Transport;
using static Kodemancer.Core.Tests.Providers.ChatCompletions.ChatFixtures;

namespace Kodemancer.Core.Tests.Providers.ChatCompletions;

public class ChatRequestWriterTests
{
    private static string Body(ModelRequest request, MaxTokensField field = MaxTokensField.MaxTokens, bool stream = false) =>
        Utf8(ChatRequestWriter.Write(request, field, stream).Value);

    [Fact]
    public void Write_ToolsToolCallsResultsAndJsonMode_MatchesGolden_PRV028()
    {
        var request = new ModelRequest("gpt-test",
        [
            ChatMessage.System("You are terse."),
            ChatMessage.User("read a.txt"),
            new ChatMessage(MessageRole.Assistant, [new TextPart("ok"), new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}""")]),
            ChatMessage.ToolResult("call_1", "hello", isError: true),
        ])
        {
            Tools = [Tool("read_file")],
            Effort = Effort.Medium,
            ResponseJson = true,
            MaxOutputTokens = 512,
        };

        var golden = Compact("""
            {"model":"gpt-test","messages":[
              {"role":"system","content":"You are terse."},
              {"role":"user","content":"read a.txt"},
              {"role":"assistant","content":"ok","tool_calls":[{"id":"call_1","type":"function","function":{"name":"read_file","arguments":"{\"path\":\"a.txt\"}"}}]},
              {"role":"tool","tool_call_id":"call_1","content":"hello"}],
             "tools":[{"type":"function","function":{"name":"read_file","description":"Reads a file.","parameters":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}}}],
             "reasoning_effort":"medium","response_format":{"type":"json_object"},"max_tokens":512}
            """);
        Assert.Equal(golden, Compact(Body(request)));
    }

    [Fact]
    public void Write_AssistantWithOnlyToolCalls_SendsNullContent()
    {
        var request = new ModelRequest("m", [new ChatMessage(MessageRole.Assistant, [new ToolCallPart("c", "t", "{}")])]);

        Assert.Contains("\"content\":null", Body(request), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_NoEffort_OmitsReasoningEffort_PRV003()
    {
        var body = Body(Simple());

        Assert.Equal("""{"model":"gpt-test","messages":[{"role":"user","content":"hi"}]}""", body);
    }

    [Theory]
    [InlineData(Effort.Low, "low")]
    [InlineData(Effort.High, "high")]
    public void Write_Effort_UsesReasoningEffortField_PRV003(Effort effort, string expected)
    {
        Assert.Contains($"\"reasoning_effort\":\"{expected}\"", Body(Simple() with { Effort = effort }), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_WebSearchAndCacheKey_AreIgnored_PRV028()
    {
        var plain = Body(Simple());

        var decorated = Body(Simple() with { WebSearch = true, WebSearchMaxUses = 3, CacheKey = "km-abc" });

        Assert.Equal(plain, decorated);
    }

    [Fact]
    public void Write_MaxCompletionTokensField_UsesThatName()
    {
        var body = Body(Simple() with { MaxOutputTokens = 100 }, MaxTokensField.MaxCompletionTokens);

        Assert.Contains("\"max_completion_tokens\":100", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"max_tokens\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_Stream_AddsStreamAndIncludeUsage_PRV030()
    {
        Assert.EndsWith("\"stream\":true,\"stream_options\":{\"include_usage\":true}}", Body(Simple(), stream: true), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_UserImages_AreImageUrlParts_PRV028()
    {
        var request = new ModelRequest("m",
        [
            new ChatMessage(MessageRole.User,
            [
                new TextPart("look"),
                ImagePart.FromBytes([1, 2, 3], "image/png"),
                ImagePart.FromUrl(new Uri("https://img.example.test/a.jpg"), "image/jpeg"),
            ]),
        ]);

        var golden = """{"model":"m","messages":[{"role":"user","content":[{"type":"text","text":"look"},{"type":"image_url","image_url":{"url":"data:image/png;base64,AQID"}},{"type":"image_url","image_url":{"url":"https://img.example.test/a.jpg"}}]}]}""";
        Assert.Equal(golden, Body(request));
    }

    [Fact]
    public void Write_ToolResultWithoutCallId_IsConfigErrorBeforeSending_PRV057()
    {
        var request = new ModelRequest("m", [ChatMessage.ToolResult(" ", "x")]);

        var result = ChatRequestWriter.Write(request, MaxTokensField.MaxTokens, stream: false);

        Assert.Equal(new ProviderError.InvalidConfig("tool_result_without_call_id"), result.Error);
    }

    [Fact]
    public void Write_ToolCallWithoutId_IsConfigError_PRV058()
    {
        var request = new ModelRequest("m", [new ChatMessage(MessageRole.Assistant, [new ToolCallPart("", "t", "{}")])]);

        Assert.Equal(new ProviderError.InvalidConfig("tool_call_without_id"), ChatRequestWriter.Write(request, MaxTokensField.MaxTokens, false).Error);
    }

    [Fact]
    public void Write_ImageInToolMessage_IsConfigError()
    {
        var request = new ModelRequest("m", [new ChatMessage(MessageRole.Tool, [new ToolResultPart("c", "x"), ImagePart.FromBytes([1], "image/png")])]);

        Assert.Equal(new ProviderError.InvalidConfig("image_outside_user_message"), ChatRequestWriter.Write(request, MaxTokensField.MaxTokens, false).Error);
    }

    [Fact]
    public void Write_OpaqueItemsOfOtherProtocols_AreNotSent()
    {
        var request = new ModelRequest("m",
            [new ChatMessage(MessageRole.Assistant, [new TextPart("a"), new OpaqueProviderItem(ProtocolFamily.OpenAIResponses, """{"type":"reasoning"}""")])]);

        Assert.Equal("""{"model":"m","messages":[{"role":"assistant","content":"a"}]}""", Body(request));
    }

    [Theory]
    [InlineData("https://api.example.test/v1/", "https://api.example.test/v1/chat/completions")]
    [InlineData("http://localhost:11434/v1", "http://localhost:11434/v1/chat/completions")]
    [InlineData("https://openrouter.ai/api/v1", "https://openrouter.ai/api/v1/chat/completions")]
    public void Create_BaseUrl_TrimsSlashAndPostsToChatCompletions_PRV004(string baseUrl, string endpoint)
    {
        var connection = ChatCompletionsConnection.Create("c", baseUrl, null).Value;

        Assert.Equal(endpoint, connection.Endpoint.AbsoluteUri);
    }

    [Theory]
    [InlineData("", "empty_base_url")]
    [InlineData("  /", "empty_base_url")]
    [InlineData("ftp://x.test", "invalid_base_url")]
    [InlineData("https://user:pw@x.test", "invalid_base_url")]
    [InlineData("https://x.test/v1?a=1", "invalid_base_url")]
    [InlineData("not a url", "invalid_base_url")]
    public void Create_BadBaseUrl_IsConfigError_PRV004(string baseUrl, string code)
    {
        Assert.Equal(new ProviderError.InvalidConfig(code), ChatCompletionsConnection.Create("c", baseUrl, null).Error);
    }

    [Fact]
    public void Create_KeyWithNewline_IsConfigErrorWithoutEcho_PRV005()
    {
        var secret = "sk-" + "bad\nkey";

        var error = ChatCompletionsConnection.Create("c", "https://x.test", new SecretValue(secret)).Error;

        Assert.Equal(new ProviderError.InvalidConfig("invalid_api_key"), error);
        Assert.DoesNotContain("bad", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://api.openai.com/v1", MaxTokensField.MaxCompletionTokens)]
    [InlineData("https://api.deepseek.com", MaxTokensField.MaxTokens)]
    [InlineData("http://localhost:11434/v1", MaxTokensField.MaxTokens)]
    public void Create_WithoutField_PicksMaxTokensFieldByHost(string baseUrl, MaxTokensField expected)
    {
        Assert.Equal(expected, ChatCompletionsConnection.Create("c", baseUrl, null).Value.MaxTokensField);
    }

    [Fact]
    public void Connection_ToString_DoesNotLeakKey_PRV007()
    {
        var key = "sk-" + "secret-value";

        var connection = ChatCompletionsConnection.Create("c", "https://x.test", new SecretValue(key)).Value;

        Assert.DoesNotContain(key, connection.ToString(), StringComparison.Ordinal);
    }
}

using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Responses;
using static Kodemancer.Core.Tests.Providers.Responses.ResponsesFixtures;

namespace Kodemancer.Core.Tests.Providers.Responses;

public class ResponsesRequestWriterTests
{
    private static string Write(ModelRequest request, bool stream = false) =>
        System.Text.Encoding.UTF8.GetString(ResponsesRequestWriter.Write(request, stream).Value);

    private static JsonElement Input(ModelRequest request)
    {
        using var doc = JsonDocument.Parse(Write(request));
        return doc.RootElement.GetProperty("input").Clone();
    }

    private static ChatMessage Assistant(params ContentPart[] parts) => new(MessageRole.Assistant, parts);

    private static OpaqueProviderItem Item(string raw) => new(ProtocolFamily.OpenAIResponses, raw);

    [Fact]
    public void Write_FullRequest_MatchesGolden_PRV031_PRV003_PRV064()
    {
        var request = new ModelRequest("gpt-test",
        [
            ChatMessage.System("Be brief."),
            ChatMessage.System("Use tools."),
            ChatMessage.User("read a.txt"),
            Assistant(new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}""")),
            ChatMessage.ToolResult("call_1", "hello"),
        ])
        {
            Tools = [Tool("read_file")],
            Effort = Effort.High,
            MaxOutputTokens = 2048,
            CacheKey = "km-abc-s1-0123",
        };

        var golden = Compact("""
            {"model":"gpt-test","instructions":"Be brief.\n\nUse tools.",
             "input":[
               {"role":"user","content":"read a.txt"},
               {"type":"function_call","call_id":"call_1","name":"read_file","arguments":"{\"path\":\"a.txt\"}"},
               {"type":"function_call_output","call_id":"call_1","output":"hello"}],
             "tools":[{"type":"function","name":"read_file","description":"Reads a file.",
               "parameters":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]},"strict":false}],
             "reasoning":{"effort":"high"},
             "max_output_tokens":2048,
             "prompt_cache_key":"km-abc-s1-0123",
             "store":false,
             "include":["reasoning.encrypted_content"]}
            """);
        Assert.Equal(golden, Write(request));
    }

    [Fact]
    public void Write_MinimalRequest_OmitsOptionalFieldsButKeepsStoreFalse_PRV031()
    {
        Assert.Equal("""{"model":"gpt-test","input":[{"role":"user","content":"hi"}],"store":false}""", Write(Simple()));
    }

    [Fact]
    public void Write_StreamWithEffort_AddsSummaryAutoAndStream_PRV031()
    {
        var body = Write(Simple() with { Effort = Effort.Low }, stream: true);

        Assert.Contains("\"reasoning\":{\"effort\":\"low\",\"summary\":\"auto\"}", body, StringComparison.Ordinal);
        Assert.EndsWith("\"store\":false,\"include\":[\"reasoning.encrypted_content\"],\"stream\":true}", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_WebSearch_AddsTheHostedToolAlone_PRV031()
    {
        Assert.Contains("\"tools\":[{\"type\":\"web_search\"}]", Write(Simple() with { WebSearch = true, WebSearchMaxUses = 3 }), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_UserImages_AreInputImageParts_PRV031()
    {
        var user = new ChatMessage(MessageRole.User, [new TextPart("what is this?"), ImagePart.FromBytes([1, 2, 3], "image/png")]);

        var input = Input(new ModelRequest("m", [user]));

        Assert.Equal(
            Compact("""[{"role":"user","content":[{"type":"input_text","text":"what is this?"},{"type":"input_image","image_url":"data:image/png;base64,AQID"}]}]"""),
            input.GetRawText());
    }

    [Fact]
    public void Write_JsonModeWithoutTheWord_AppendsHintToLastUser_PRV032()
    {
        var request = new ModelRequest("m", [ChatMessage.System("Answer in JSON."), ChatMessage.User("first"), ChatMessage.User("give the verdict")])
        {
            ResponseJson = true,
        };

        var body = Write(request);

        Assert.Contains("\"text\":{\"format\":{\"type\":\"json_object\"}}", body, StringComparison.Ordinal);
        var input = Input(request);
        Assert.Equal("first", input[0].GetProperty("content").GetString());
        Assert.Equal("give the verdict\n\nRespond in JSON.", input[1].GetProperty("content").GetString());
    }

    [Fact]
    public void Write_JsonModeWithTheWordInInput_LeavesInputUnchanged_PRV032()
    {
        var input = Input(new ModelRequest("m", [ChatMessage.User("Reply with a Json object.")]) { ResponseJson = true });

        Assert.Equal("Reply with a Json object.", input[0].GetProperty("content").GetString());
    }

    [Fact]
    public void Write_JsonModeWithoutUserMessage_AddsHintMessage_PRV032()
    {
        var input = Input(new ModelRequest("m", [ChatMessage.System("s")]) { ResponseJson = true });

        Assert.Equal("""[{"role":"user","content":"Respond in JSON."}]""", input.GetRawText());
    }

    [Fact]
    public void Write_JsonModeWithImageMessage_HintGoesOnItsLastInputText_PRV032()
    {
        var user = new ChatMessage(MessageRole.User, [new TextPart("look"), ImagePart.FromBytes([1], "image/png")]);

        var content = Input(new ModelRequest("m", [user]) { ResponseJson = true })[0].GetProperty("content");

        Assert.Equal("look\n\nRespond in JSON.", content[0].GetProperty("text").GetString());
    }

    [Fact]
    public void Write_StoredItems_AreResentVerbatimFollowedByOutputs_PRV033()
    {
        var turn = Assistant(new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""), Item(Reasoning), Item(ReadCall));
        var request = new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.ToolResult("call_1", "data")]);

        var body = Write(request);

        // Byte for byte: the encrypted blob keeps its '+' and '/' unescaped.
        Assert.Contains("," + Reasoning + "," + ReadCall + ",{\"type\":\"function_call_output\",\"call_id\":\"call_1\",\"output\":\"data\"}", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_SyntheticIdFilledByTheLoop_IsMirroredIntoTheStoredCall_PRV058()
    {
        var turn = Assistant(new ToolCallPart("km-synth-1", "read_file", """{"path":"a.txt"}"""), Item(Reasoning), Item(ReadCallWithoutId));
        var input = Input(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.ToolResult("km-synth-1", "data")]));

        Assert.Equal(Reasoning, input[1].GetRawText());
        Assert.Equal("km-synth-1", input[2].GetProperty("call_id").GetString());
        Assert.Equal("fc_1", input[2].GetProperty("id").GetString());
        Assert.Equal("km-synth-1", input[3].GetProperty("call_id").GetString());
    }

    [Fact]
    public void Write_ArgumentsRewrittenByCompaction_AreUpdatedInTheStoredCall_PRV059()
    {
        var turn = Assistant(new ToolCallPart("call_1", "read_file", """{"path":"[cut]"}"""), Item(Reasoning), Item(ReadCall));

        var input = Input(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.ToolResult("call_1", "x")]));

        Assert.Equal("""{"path":"[cut]"}""", input[2].GetProperty("arguments").GetString());
        Assert.Equal(Encrypted, input[1].GetProperty("encrypted_content").GetString());
    }

    [Fact]
    public void Write_ReleasedReasoning_RebuildsTextAndCallsWithoutReasoning_PRV033_LTP027()
    {
        // What ReasoningRelease.Strip leaves: the canonical parts only.
        var turn = Assistant(new TextPart("Reading."), new ToolCallPart("call_1", "read_file", "{}"));

        var input = Input(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.ToolResult("call_1", "x")]));

        Assert.Equal(
            Compact("""
                [{"role":"user","content":"go"},{"role":"assistant","content":"Reading."},
                 {"type":"function_call","call_id":"call_1","name":"read_file","arguments":"{}"},
                 {"type":"function_call_output","call_id":"call_1","output":"x"}]
                """),
            input.GetRawText());
    }

    [Fact]
    public void Write_RebuiltTurnWithOnlyCalls_HasNoEmptyAssistantItem_PRV033()
    {
        var input = Input(new ModelRequest("m", [ChatMessage.User("go"), Assistant(new ToolCallPart("c", "list_dir", "{}")), ChatMessage.ToolResult("c", "x")]));

        Assert.Equal("function_call", input[1].GetProperty("type").GetString());
        Assert.Equal(3, input.GetArrayLength());
    }

    [Fact]
    public void Write_StoredItemsThatNoLongerMatchTheCalls_AreRebuilt_PRV033()
    {
        // The message has two calls but only one stored call: the stored set is stale.
        var turn = Assistant(
            new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""),
            new ToolCallPart("call_2", "list_dir", "{}"),
            Item(Reasoning),
            Item(ReadCall));

        var input = Input(new ModelRequest("m", [ChatMessage.User("go"), turn, new ChatMessage(MessageRole.Tool,
            [new ToolResultPart("call_1", "a"), new ToolResultPart("call_2", "b")])]));

        Assert.DoesNotContain(input.EnumerateArray(), i => i.TryGetProperty("type", out var t) && t.GetString() == "reasoning");
        Assert.Equal(["function_call", "function_call", "function_call_output", "function_call_output"],
            input.EnumerateArray().Skip(1).Select(i => i.GetProperty("type").GetString()));
    }

    [Fact]
    public void Write_StoredTextThatDiffersFromTheMessage_IsRebuilt_PRV033()
    {
        var turn = Assistant(new TextPart("edited"), Item(Reasoning), Item(Message("original")));

        var input = Input(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.User("next")]));

        Assert.Equal("""{"role":"assistant","content":"edited"}""", input[1].GetRawText());
    }

    [Fact]
    public void Write_ReasoningWithoutEncryptedContentOrTrailing_IsDropped()
    {
        var turn = Assistant(new TextPart("Done."), Item(ReasoningWithoutContent), Item(Message("Done.")), Item(Reasoning));

        var input = Input(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.User("next")]));

        Assert.Equal(3, input.GetArrayLength());
        Assert.Equal("message", input[1].GetProperty("type").GetString());
        Assert.False(input[1].TryGetProperty("id", out _)); // F-01: its reasoning went away.
    }

    [Fact]
    public void Write_ReasoningWithoutEncryptedContent_SendsSiblingCallWithoutItsId_ReviewF01()
    {
        var turn = Assistant(new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""), Item(ReasoningWithoutContent), Item(ReadCall));

        var body = Write(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.ToolResult("call_1", "x")]));

        Assert.DoesNotContain("\"id\":\"fc_1\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("rs_9", body, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"function_call\",\"status\":\"completed\",\"arguments\":\"{\\\"path\\\":\\\"a.txt\\\"}\",\"call_id\":\"call_1\",\"name\":\"read_file\"}", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_TrailingReasoningDropped_AlsoStripsTheTurnsIds_ReviewF01()
    {
        var turn = Assistant(new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""), Item(ReadCall), Item(Reasoning));

        var body = Write(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.ToolResult("call_1", "x")]));

        Assert.DoesNotContain("\"id\":\"fc_1\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain(Encrypted, body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_AllReasoningEncrypted_KeepsItemIdsByteForByte_PRV033()
    {
        var turn = Assistant(new TextPart("Done."), new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""),
            Item(Reasoning), Item(Message("Done.")), Item(ReadCall));

        var body = Write(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.ToolResult("call_1", "x")]));

        Assert.Contains("," + Reasoning + "," + Message("Done.") + "," + ReadCall + ",", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_StoredCallThatCannotBeEdited_RebuildsTheTurnWithoutThrowing_ReviewF01()
    {
        // Duplicate keys: readable by JsonDocument, not editable as a JsonObject. The id needs mirroring.
        var tampered = """{"type":"function_call","name":"read_file","name":"read_file","arguments":"{}"}""";
        var turn = Assistant(new ToolCallPart("km-synth-1", "read_file", "{}"), Item(Reasoning), Item(tampered));

        var input = Input(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.ToolResult("km-synth-1", "x")]));

        Assert.Equal("""{"type":"function_call","call_id":"km-synth-1","name":"read_file","arguments":"{}"}""", input[1].GetRawText());
        Assert.Equal(3, input.GetArrayLength());
    }

    [Fact]
    public void Write_StoredWebSearchCall_IsNeverResent_PRV033()
    {
        var search = """{"id":"ws_1","type":"web_search_call","status":"completed"}""";
        var turn = Assistant(new TextPart("Found."), Item(search), Item(Message("Found.")));

        var body = Write(new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.User("next")]));

        Assert.DoesNotContain("web_search_call", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_OtherFamiliesItems_AreIgnored()
    {
        var turn = Assistant(new TextPart("hi"), new OpaqueProviderItem(ProtocolFamily.AnthropicMessages, """{"type":"thinking"}"""));

        var input = Input(new ModelRequest("m", [ChatMessage.User("go"), turn]));

        Assert.Equal("""{"role":"assistant","content":"hi"}""", input[1].GetRawText());
    }

    [Theory]
    [InlineData("", "tool_result_without_call_id")]
    [InlineData("call_unknown", "tool_result_without_call")]
    public void Write_ToolResultWithoutItsCall_FailsLocally_PRV057(string callId, string code)
    {
        var result = ResponsesRequestWriter.Write(new ModelRequest("m", [ChatMessage.User("go"), ChatMessage.ToolResult(callId, "x")]), stream: false);

        Assert.Equal(new ProviderError.InvalidConfig(code), result.Error);
    }

    [Fact]
    public void Write_CallStillWithoutId_FailsLocally_PRV058()
    {
        var turn = Assistant(new ToolCallPart("", "read_file", "{}"), Item(ReadCallWithoutId));

        var result = ResponsesRequestWriter.Write(new ModelRequest("m", [ChatMessage.User("go"), turn]), stream: false);

        Assert.Equal(new ProviderError.InvalidConfig("tool_call_without_id"), result.Error);
    }

    [Fact]
    public void Write_ImageInAssistantMessage_FailsLocally()
    {
        var turn = Assistant(new TextPart("x"), ImagePart.FromBytes([1], "image/png"));

        Assert.Equal(new ProviderError.InvalidConfig("image_outside_user_message"),
            ResponsesRequestWriter.Write(new ModelRequest("m", [turn]), stream: false).Error);
    }
}

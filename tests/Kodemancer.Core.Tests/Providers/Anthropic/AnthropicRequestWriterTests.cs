using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using static Kodemancer.Core.Tests.Providers.Anthropic.AnthropicFixtures;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

public class AnthropicRequestWriterTests
{
    private static readonly AnthropicRequestWriter.Settings Plain = new(32000, AnthropicThinkingStyle.Adaptive, Stream: false);

    private static string Write(ModelRequest request, AnthropicRequestWriter.Settings? settings = null) =>
        Encoding.UTF8.GetString(AnthropicRequestWriter.Write(request, settings ?? Plain).Value);

    private static ProviderError Fail(ModelRequest request) => AnthropicRequestWriter.Write(request, Plain).Error;

    private static ChatMessage Assistant(params ContentPart[] parts) => new(MessageRole.Assistant, parts);

    private static OpaqueProviderItem Item(string raw) => new(ProtocolFamily.AnthropicMessages, raw);

    [Fact]
    public void Write_ToolLoopRequest_MatchesTheGoldenBody_PRV036_PRV063_PRV003()
    {
        var request = new ModelRequest("claude-test",
        [
            ChatMessage.System("You are careful."),
            ChatMessage.System("Be brief."),
            ChatMessage.User("read a.txt"),
            Assistant(new ToolCallPart("toolu_1", "read_file", """{"path":"a.txt"}"""), Item(Thinking), Item(ReadUse)),
            ChatMessage.ToolResult("toolu_1", "hello"),
            ChatMessage.User("Reminder: be brief."),
        ])
        { Tools = [Tool("read_file"), Tool("list_dir")], Effort = Effort.High };

        var body = Write(request, Plain with { Stream = true });

        Assert.Equal(Compact($$$"""
            {"model":"claude-test","max_tokens":32000,
             "system":[{"type":"text","text":"You are careful."},{"type":"text","text":"Be brief.","cache_control":{"type":"ephemeral"}}],
             "messages":[
               {"role":"user","content":[{"type":"text","text":"read a.txt"}]},
               {"role":"assistant","content":[{{{Thinking}}},{{{ReadUse}}}]},
               {"role":"user","content":[{"type":"tool_result","tool_use_id":"toolu_1","content":"hello"},
                                         {"type":"text","text":"Reminder: be brief.","cache_control":{"type":"ephemeral"}}]}],
             "tools":[{"name":"read_file","description":"Reads a file.","input_schema":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}},
                      {"name":"list_dir","description":"Reads a file.","input_schema":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]},"cache_control":{"type":"ephemeral"}}],
             "thinking":{"type":"adaptive","display":"summarized"},
             "output_config":{"effort":"high"},
             "stream":true}
            """), body);
    }

    [Fact]
    public void Write_WithoutEffort_HasNoThinkingNorOutputConfig_PRV003()
    {
        var body = Write(Simple());

        Assert.Equal(
            """{"model":"claude-test","max_tokens":32000,"messages":[{"role":"user","content":[{"type":"text","text":"hi","cache_control":{"type":"ephemeral"}}]}]}""",
            body);
    }

    [Theory]
    [InlineData(Effort.Low, 32000, 2048)]
    [InlineData(Effort.Medium, 32000, 8192)]
    [InlineData(Effort.High, 64000, 16384)]
    [InlineData(Effort.High, 32000, 16000)]
    [InlineData(Effort.High, 4096, 2048)]
    public void Write_BudgetStyle_DerivesTheBudgetFromEffort_PRV039(Effort effort, int maxTokens, int budget)
    {
        var body = Write(Simple() with { Effort = effort }, new(maxTokens, AnthropicThinkingStyle.Budget, false));

        var expected = "\"thinking\":{\"type\":\"enabled\",\"budget_tokens\":" + budget + "},\"output_config\":{\"effort\":\"" + effort.ToString().ToLowerInvariant() + "\"}";
        Assert.Contains(expected, body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_BudgetStyleWithTooFewTokens_TurnsThinkingOffButKeepsEffort_PRV039()
    {
        var body = Write(Simple() with { Effort = Effort.Low }, new(1500, AnthropicThinkingStyle.Budget, false));

        Assert.DoesNotContain("thinking", body, StringComparison.Ordinal);
        Assert.Contains("\"output_config\":{\"effort\":\"low\"}", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ConsecutiveRoles_AreMergedAndToolResultsGoFirst_PRV036()
    {
        var request = new ModelRequest("m",
        [
            ChatMessage.User("one"),
            Assistant(new ToolCallPart("t1", "read_file", "{}"), new ToolCallPart("t2", "list_dir", "{}")),
            ChatMessage.User("note before results"),
            ChatMessage.ToolResult("t1", ""),
            ChatMessage.ToolResult("t2", "boom", isError: true),
        ]);

        using var doc = JsonDocument.Parse(Write(request));
        var messages = doc.RootElement.GetProperty("messages").EnumerateArray().ToArray();

        Assert.Equal(3, messages.Length);
        var last = messages[2].GetProperty("content").EnumerateArray().Select(b => b.GetRawText()).ToArray();
        Assert.Equal("""{"type":"tool_result","tool_use_id":"t1"}""", last[0]); // empty content omitted
        Assert.Equal("""{"type":"tool_result","tool_use_id":"t2","content":"boom","is_error":true}""", last[1]);
        Assert.Equal("""{"type":"text","text":"note before results","cache_control":{"type":"ephemeral"}}""", last[2]);
    }

    [Fact]
    public void Write_Images_AreBase64OrUrlSources_PRV036()
    {
        var png = ImagePart.FromBytes([1, 2, 3], "image/png");
        var url = ImagePart.FromUrl(new Uri("https://img.example.test/a.png"), "image/png");
        var request = new ModelRequest("m", [new ChatMessage(MessageRole.User, [new TextPart("look"), png, url])]);

        var body = Write(request);

        Assert.Contains("""{"type":"image","source":{"type":"base64","media_type":"image/png","data":"AQID"}}""", body, StringComparison.Ordinal);
        Assert.Contains("""{"type":"image","source":{"type":"url","url":"https://img.example.test/a.png"},"cache_control":{"type":"ephemeral"}}""", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_NoDeclaredToolsButHistoryCalls_DeclaresTheUsedToolsOnce_PRV037()
    {
        var request = new ModelRequest("m",
        [
            ChatMessage.User("summarize"),
            Assistant(new ToolCallPart("t1", "read_file", "{}"), new ToolCallPart("t2", "read_file", "{}")),
            ChatMessage.ToolResult("t1", "a"),
            ChatMessage.ToolResult("t2", "b"),
        ]);

        using var doc = JsonDocument.Parse(Write(request));

        var tool = Assert.Single(doc.RootElement.GetProperty("tools").EnumerateArray());
        Assert.Equal(
            """{"name":"read_file","description":"tool used earlier in this conversation; do not call now","input_schema":{"type":"object"},"cache_control":{"type":"ephemeral"}}""",
            tool.GetRawText());
    }

    [Fact]
    public void Write_WebSearch_GoesFirstWithMaxUses_PRV042()
    {
        var body = Write(Simple() with { WebSearch = true, WebSearchMaxUses = 3, Tools = [Tool("read_file")] });

        Assert.Contains("\"tools\":[{\"type\":\"web_search_20260318\",\"name\":\"web_search\",\"max_uses\":3},{\"name\":\"read_file\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_JsonModeWithoutMention_AppendsTheHintToTheLastUserMessage_PRV041()
    {
        var body = Write(Simple() with { ResponseJson = true });

        Assert.Contains(
            """{"role":"user","content":[{"type":"text","text":"hi"},{"type":"text","text":"Respond in JSON.","cache_control":{"type":"ephemeral"}}]}""",
            body,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Respond in JSON", Write(new ModelRequest("m", [ChatMessage.System("Answer in json."), ChatMessage.User("hi")]) { ResponseJson = true }), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_EmptyTextAndEmptyMessages_AreDropped_PRV040()
    {
        var request = new ModelRequest("m", [ChatMessage.User("a"), ChatMessage.User(""), ChatMessage.Assistant(""), ChatMessage.User("b")]);

        using var doc = JsonDocument.Parse(Write(request));

        var message = Assert.Single(doc.RootElement.GetProperty("messages").EnumerateArray());
        Assert.Equal(2, message.GetProperty("content").GetArrayLength());
    }

    [Fact]
    public void Write_ToolResultWithoutCallId_FailsLocally_PRV057()
    {
        Assert.Equal(new ProviderError.InvalidConfig("tool_result_without_call_id"), Fail(new ModelRequest("m", [ChatMessage.User("x"), ChatMessage.ToolResult("", "r")])));
        Assert.Equal(new ProviderError.InvalidConfig("tool_result_without_call"), Fail(new ModelRequest("m", [ChatMessage.User("x"), ChatMessage.ToolResult("t9", "r")])));
        Assert.Equal(new ProviderError.InvalidConfig("tool_call_without_id"), Fail(new ModelRequest("m", [ChatMessage.User("x"), Assistant(new ToolCallPart("", "read_file", "{}"))])));
        Assert.Equal(new ProviderError.InvalidConfig("image_outside_user_message"), Fail(new ModelRequest("m", [ChatMessage.User("x"), Assistant(new TextPart("t"), ImagePart.FromBytes([1], "image/png"))])));
    }

    [Fact]
    public void Write_LoopSteps_KeepEveryEarlierByteAndOnlyMoveTheLastBreakpoint_PRV063_LTP030()
    {
        var history = new List<ChatMessage> { ChatMessage.System("sys"), ChatMessage.User("read a.txt") };
        var tools = new ToolDefinition[] { Tool("read_file") };
        var bodies = new List<JsonElement>();
        for (var step = 1; step <= 3; step++)
        {
            bodies.Add(Parse(Write(new ModelRequest("m", history) { Tools = tools, Effort = Effort.Medium })));
            var use = ReadUse.Replace("toolu_1", $"toolu_{step}", StringComparison.Ordinal);
            var thinking = Thinking.Replace("first", $"first {step}", StringComparison.Ordinal);
            history.Add(Assistant(new ToolCallPart($"toolu_{step}", "read_file", """{"path":"a.txt"}"""), Item(thinking), Item(use)));
            history.Add(ChatMessage.ToolResult($"toolu_{step}", $"content {step}"));
        }

        for (var i = 1; i < bodies.Count; i++)
        {
            Assert.Equal(bodies[0].GetProperty("system").GetRawText(), bodies[i].GetProperty("system").GetRawText());
            Assert.Equal(bodies[0].GetProperty("tools").GetRawText(), bodies[i].GetProperty("tools").GetRawText());
            var before = Unmarked(bodies[i - 1]);
            var after = Unmarked(bodies[i]);
            Assert.Equal(before, after.Take(before.Length));
            Assert.Equal(1, Breakpoints(bodies[i]));
            Assert.True(bodies[i].GetRawText().Split("cache_control").Length - 1 <= 4);
        }
    }

    /// <summary>The message blocks without breakpoint markers, flattened in order.</summary>
    private static string[] Unmarked(JsonElement body) =>
        body.GetProperty("messages").EnumerateArray()
            .SelectMany(m => m.GetProperty("content").EnumerateArray().Select(b => m.GetProperty("role").GetString() + ":" + b.GetRawText()
                .Replace(",\"cache_control\":{\"type\":\"ephemeral\"}", string.Empty, StringComparison.Ordinal)))
            .ToArray();

    private static int Breakpoints(JsonElement body) =>
        body.GetProperty("messages").GetRawText().Split("cache_control").Length - 1;

    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}

using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Gemini;
using static Kodemancer.Core.Tests.Providers.Gemini.GeminiFixtures;

namespace Kodemancer.Core.Tests.Providers.Gemini;

public class GeminiRequestWriterTests
{
    private static readonly GeminiRequestWriter.Settings Plain = new(null, Stream: false);

    private static string Write(ModelRequest request, GeminiRequestWriter.Settings? settings = null) =>
        Encoding.UTF8.GetString(GeminiRequestWriter.Write(request, settings ?? Plain).Value);

    private static ToolDefinition Schema(string name, string schema) => new(name, "d", JsonDocument.Parse(schema).RootElement);

    [Fact]
    public void Write_FullRequest_MatchesTheGoldenBody_PRV047_PRV048()
    {
        var assistant = new ChatMessage(MessageRole.Assistant, [new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""), Item(Thought), Item(ReadCall)]);
        var request = new ModelRequest("gemini-test",
        [
            ChatMessage.System("Be brief."),
            ChatMessage.System(""),
            ChatMessage.System("Use tools."),
            ChatMessage.User("read a.txt"),
            new ChatMessage(MessageRole.User, [new TextPart("and this"), ImagePart.FromBytes([1, 2, 3], "image/png"), new TextPart("")]),
            assistant,
            ChatMessage.ToolResult("call_1", "hello"),
        ])
        {
            Tools = [Tool("read_file")],
            Effort = Effort.High,
        };

        var body = Write(request, new GeminiRequestWriter.Settings(8192, Stream: true));

        var expected = $$$"""
            {"model":"gemini-test","store":false,"input":[
              {"type":"user_input","content":[{"type":"text","text":"read a.txt"},{"type":"text","text":"and this"},{"type":"image","mime_type":"image/png","data":"AQID"}]},
              {{{Thought}}},{{{ReadCall}}},
              {"type":"function_result","name":"read_file","call_id":"call_1","result":{"content":[{"type":"text","text":"hello"}]}}],
             "system_instruction":"Be brief.\n\nUse tools.",
             "tools":[{"type":"function","name":"read_file","description":"Reads a file.","parameters":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}}],
             "generation_config":{"thinking_level":"high","thinking_summaries":"auto","max_output_tokens":8192},
             "stream":true}
            """;
        Assert.Equal(string.Concat(expected.Split('\n').Select(l => l.Trim())), body);
    }

    [Fact]
    public void Write_WithoutEffortOrLimit_HasNoGenerationConfigAndJsonGoesInTheResponseFormat_PRV003_PRV047()
    {
        var body = Write(Simple() with { ResponseJson = true });

        Assert.Equal(
            """{"model":"gemini-test","store":false,"input":[{"type":"user_input","content":[{"type":"text","text":"hi"}]}],"response_format":{"type":"text","mime_type":"application/json"}}""",
            body);
    }

    [Fact]
    public void Write_WebSearch_GoesFirstInTheToolsUnlessSpent_PRV051()
    {
        var with = JsonDocument.Parse(Write(Simple() with { WebSearch = true, Tools = [Tool("read_file")] })).RootElement;
        var spent = JsonDocument.Parse(Write(Simple() with { WebSearch = true, WebSearchMaxUses = 0 })).RootElement;

        Assert.Equal("""{"type":"google_search"}""", with.GetProperty("tools")[0].GetRawText());
        Assert.Equal("read_file", with.GetProperty("tools")[1].GetProperty("name").GetString());
        Assert.False(spent.TryGetProperty("tools", out _));
    }

    [Fact]
    public void Write_ToolSchema_DropsMetaKeywordsAtSchemaPositionsOnly_PRV047()
    {
        var tool = Schema("edit", """
            {"$schema":"https://json-schema.org/draft/2020-12/schema","$id":"x","type":"object","$comment":"c",
             "properties":{"$schema":{"type":"string","$comment":"a property named $schema stays"},
                           "items":{"type":"array","items":{"$id":"i","type":"string","enum":["$id"]}},
                           "mode":{"anyOf":[{"$comment":"m","type":"string"},{"type":"null"}],"default":"$schema"}},
             "required":["items"]}
            """);

        var parameters = JsonDocument.Parse(Write(Simple() with { Tools = [tool] })).RootElement.GetProperty("tools")[0].GetProperty("parameters");

        Assert.Equal(
            """{"type":"object","properties":{"$schema":{"type":"string"},"items":{"type":"array","items":{"type":"string","enum":["$id"]}},"mode":{"anyOf":[{"type":"string"},{"type":"null"}],"default":"$schema"}},"required":["items"]}""",
            parameters.GetRawText());
    }

    [Theory]
    [InlineData("""{"type":"object","properties":{}}""")]
    [InlineData("""{"type":"object"}""")]
    [InlineData("""{}""")]
    [InlineData("""true""")]
    public void Write_ToolWithoutParameters_SendsNoParameters_PRV047(string schema)
    {
        var tool = JsonDocument.Parse(Write(Simple() with { Tools = [Schema("now", schema)] })).RootElement.GetProperty("tools")[0];

        Assert.Equal("""{"type":"function","name":"now","description":"d"}""", tool.GetRawText());
    }

    [Fact]
    public void Write_ResultWhoseCallIsNotInTheHistory_UsesThePlaceholderName_PRV047()
    {
        var input = JsonDocument.Parse(Write(new ModelRequest("m", [ChatMessage.User("go"), ChatMessage.ToolResult("lost", "")]))).RootElement.GetProperty("input");

        Assert.Equal(
            """{"type":"function_result","name":"function","call_id":"lost","result":{"content":[{"type":"text","text":""}]}}""",
            input[1].GetRawText());
    }

    [Theory]
    [InlineData("", "tool_result_without_call_id")]
    [InlineData("  ", "tool_result_without_call_id")]
    public void Write_ResultWithoutCallId_FailsLocally_PRV057(string id, string code)
    {
        var result = GeminiRequestWriter.Write(new ModelRequest("m", [ChatMessage.User("go"), ChatMessage.ToolResult(id, "x")]), Plain);

        Assert.Equal(new ProviderError.InvalidConfig(code), result.Error);
    }

    [Fact]
    public void Write_CallWithoutId_FailsLocally_PRV058()
    {
        var turn = new ChatMessage(MessageRole.Assistant, [new ToolCallPart("", "read_file", "{}")]);

        var result = GeminiRequestWriter.Write(new ModelRequest("m", [ChatMessage.User("go"), turn]), Plain);

        Assert.Equal(new ProviderError.InvalidConfig("tool_call_without_id"), result.Error);
    }

    [Fact]
    public void Write_ImageOutsideAUserMessage_FailsLocally()
    {
        var turn = new ChatMessage(MessageRole.Assistant, [new TextPart("x"), ImagePart.FromBytes([1], "image/png")]);

        Assert.Equal(new ProviderError.InvalidConfig("image_outside_user_message"), GeminiRequestWriter.Write(new ModelRequest("m", [turn]), Plain).Error);
    }

    [Fact]
    public void Write_UrlImage_GoesAsAUri()
    {
        var user = new ChatMessage(MessageRole.User, [ImagePart.FromUrl(new Uri("https://img.example.test/a.png"), "image/png")]);

        var input = JsonDocument.Parse(Write(new ModelRequest("m", [user]))).RootElement.GetProperty("input");

        Assert.Equal("""{"type":"user_input","content":[{"type":"image","mime_type":"image/png","uri":"https://img.example.test/a.png"}]}""", input[0].GetRawText());
    }

    [Fact]
    public void Write_UsersSeparatedByATurn_AreSeparateInputs_PRV047()
    {
        var input = JsonDocument.Parse(Write(new ModelRequest("m", [ChatMessage.User("a"), ChatMessage.Assistant("b"), ChatMessage.User("c")])))
            .RootElement.GetProperty("input").EnumerateArray().Select(s => s.GetRawText());

        Assert.Equal(
            [
                """{"type":"user_input","content":[{"type":"text","text":"a"}]}""",
                Output("b"),
                """{"type":"user_input","content":[{"type":"text","text":"c"}]}""",
            ],
            input);
    }

    [Fact]
    public void Write_SameHistory_IsByteStableAcrossSteps_PRV065()
    {
        var opening = new ChatMessage[] { ChatMessage.System("s"), ChatMessage.User("go") };
        var turn = new ChatMessage(MessageRole.Assistant, [new ToolCallPart("call_1", "read_file", """{"path":"a.txt"}"""), Item(Thought), Item(ReadCall)]);
        var first = Write(new ModelRequest("m", [.. opening, turn, ChatMessage.ToolResult("call_1", "x")]) { Tools = [Tool("read_file")] });
        var second = Write(new ModelRequest("m", [.. opening, turn, ChatMessage.ToolResult("call_1", "x"), ChatMessage.Assistant("done"), ChatMessage.User("more")]) { Tools = [Tool("read_file")] });

        var prefix = first[..first.IndexOf(']', first.IndexOf("function_result", StringComparison.Ordinal))];
        Assert.StartsWith(prefix, second, StringComparison.Ordinal);
    }
}

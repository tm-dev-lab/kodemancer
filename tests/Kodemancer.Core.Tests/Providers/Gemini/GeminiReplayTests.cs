using System.Text;
using System.Text.Json;
using Kodemancer.Core.Agents.Context;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Gemini;
using static Kodemancer.Core.Tests.Providers.Gemini.GeminiFixtures;

namespace Kodemancer.Core.Tests.Providers.Gemini;

/// <summary>How a stored assistant turn goes back in <c>input</c> (PRV-048, PRV-058, PRV-059).</summary>
public class GeminiReplayTests
{
    private static ChatMessage Assistant(params ContentPart[] parts) => new(MessageRole.Assistant, parts);

    private static readonly ToolCallPart Read = new("call_1", "read_file", """{"path":"a.txt"}""");

    private static readonly ToolCallPart List = new("call_2", "list_dir", "{}");

    /// <summary>The input steps the turn becomes (between the opening user input and the results).</summary>
    private static string[] TurnSteps(ChatMessage turn)
    {
        var results = turn.ToolCalls.Select(c => ChatMessage.ToolResult(c.Id, "r")).ToArray();
        var body = GeminiRequestWriter.Write(new ModelRequest("m", [ChatMessage.User("go"), turn, .. results]), new(null, false)).Value;
        using var doc = JsonDocument.Parse(body);
        var steps = doc.RootElement.GetProperty("input").EnumerateArray().Select(s => s.GetRawText()).ToArray();
        return steps[1..^results.Length];
    }

    [Fact]
    public void Turn_StoredSignedSteps_GoBackUnchangedWithoutBypass_PRV048()
    {
        var turn = Assistant(new TextPart("Reading."), Read, Item(Thought), Item(Output("Reading.")), Item(ReadCall));

        Assert.Equal([Thought, Output("Reading."), ReadCall], TurnSteps(turn));
    }

    [Fact]
    public void Turn_TwoCallsWithAThought_ResendsBothCallsWithOneResultEach_PRV048()
    {
        var turn = Assistant(Read, List, Item(Thought), Item(ReadCall), Item(ListCall));
        var body = GeminiRequestWriter.Write(
            new ModelRequest("m", [ChatMessage.User("go"), turn, ChatMessage.ToolResult("call_1", "a"), ChatMessage.ToolResult("call_2", "b")]), new(null, false)).Value;

        var input = JsonDocument.Parse(body).RootElement.GetProperty("input").EnumerateArray().ToArray();

        Assert.Equal([Thought, ReadCall, ListCall], input[1..4].Select(s => s.GetRawText()));
        Assert.Equal(["read_file", "list_dir"], input[4..].Select(s => s.GetProperty("name").GetString()));
        Assert.Equal(["call_1", "call_2"], input[4..].Select(s => s.GetProperty("call_id").GetString()));
    }

    [Fact]
    public void Turn_SyntheticIdFilledByTheLoop_IsMirroredAndTheThoughtStays_PRV058()
    {
        var withoutId = ReadCall.Replace("\"id\":\"call_1\",", string.Empty, StringComparison.Ordinal);
        var turn = Assistant(Read with { Id = "km-synth-1" }, Item(Thought), Item(withoutId));

        Assert.Equal(
            [Thought, """{"type":"function_call","name":"read_file","arguments":{"path":"a.txt"},"id":"km-synth-1"}"""],
            TurnSteps(turn));
    }

    [Fact]
    public void Turn_RewrittenArguments_DropTheThoughtAndResendTheBypass_PRV059_PRV048()
    {
        var turn = Assistant(new TextPart("Reading."), Read with { ArgumentsJson = """{"path":"b.txt"}""" }, Item(Thought), Item(Output("Reading.")), Item(ReadCall));

        Assert.Equal(
            [Output("Reading."), Bypass, """{"type":"function_call","id":"call_1","name":"read_file","arguments":{"path":"b.txt"}}"""],
            TurnSteps(turn));
    }

    [Fact]
    public void Turn_ReleasedByTheLoop_IsRebuiltWithTheBypassOnceBeforeTheFirstCall_PRV048_LTP027()
    {
        var stored = Assistant(new TextPart("Two."), Read, List, Item(Thought), Item(Output("Two.")), Item(ReadCall), Item(ListCall));

        var steps = TurnSteps(ReasoningRelease.Strip(stored));

        Assert.Equal(
            [
                Output("Two."),
                Bypass,
                """{"type":"function_call","id":"call_1","name":"read_file","arguments":{"path":"a.txt"}}""",
                """{"type":"function_call","id":"call_2","name":"list_dir","arguments":{}}""",
            ],
            steps);
    }

    [Fact]
    public void Turn_StoredCallsWithoutASignedThought_GetTheBypass_PRV048()
    {
        var unsigned = """{"type":"thought","summary":[{"type":"text","text":"x"}]}""";

        Assert.Equal([unsigned, Bypass, ReadCall], TurnSteps(Assistant(Read, Item(unsigned), Item(ReadCall))));
    }

    [Fact]
    public void Turn_CallsOnlyWithoutThoughtOrOutput_IsNotAGeminiTurnAndIsRebuilt_PRV048()
    {
        Assert.Equal([Bypass, ReadCall], TurnSteps(Assistant(Read, Item(ReadCall))));
    }

    [Theory]
    [InlineData(ProtocolFamily.OpenAIResponses)]
    [InlineData(ProtocolFamily.AnthropicMessages)]
    public void Turn_StoredByAnotherProvider_IsRebuilt_PRV048(ProtocolFamily family)
    {
        var turn = Assistant(new TextPart("hi"), Read, new OpaqueProviderItem(family, """{"type":"reasoning","encrypted_content":"x"}"""));

        Assert.Equal([Output("hi"), Bypass, """{"type":"function_call","id":"call_1","name":"read_file","arguments":{"path":"a.txt"}}"""], TurnSteps(turn));
    }

    [Fact]
    public void Turn_StoredTextThatNoLongerMatches_IsRebuiltWithoutTheThought_PRV048()
    {
        var turn = Assistant(new TextPart("Edited."), Item(Thought), Item(Output("Original.")));

        Assert.Equal([Output("Edited.")], TurnSteps(turn));
    }

    [Fact]
    public void Turn_EmptyStoredOutputAndSignedInternalSteps_FilterTheEmptyAndKeepTheRest_PRV048_PRV051()
    {
        var search = """{"type":"google_search_call","id":"gs_1","arguments":{"queries":["a"]},"signature":"sig+1"}""";
        var result = """{"type":"google_search_result","call_id":"gs_1","result":[{"url":"https://a.test"}],"signature":"sig+2"}""";
        var turn = Assistant(new TextPart("Found."), Item(Output("")), Item(Thought), Item(search), Item(result), Item(Output("Found.")));

        Assert.Equal([Thought, search, result, Output("Found.")], TurnSteps(turn));
    }

    [Fact]
    public void Turn_ArgumentsWithDuplicateKeys_AreRebuiltAsAnEmptyObjectWithoutThrowing_PRV059()
    {
        var turn = Assistant(new ToolCallPart("call_1", "read_file", """{"path":"a","path":"b"}"""));

        Assert.Equal([Bypass, """{"type":"function_call","id":"call_1","name":"read_file","arguments":{}}"""], TurnSteps(turn));
    }

    [Fact]
    public void Turn_StoredCallWithDuplicateKeyArguments_GoesBackAsReceived()
    {
        var dup = """{"type":"function_call","id":"call_1","name":"read_file","arguments":{"p":1,"p":2}}""";
        var parsed = GeminiResponseReader.Parse(Encoding.UTF8.GetBytes(Calls(Thought, dup))).Value.Message;

        Assert.Equal("""{"p":1,"p":2}""", Assert.Single(parsed.ToolCalls).ArgumentsJson);
        Assert.Equal([Thought, dup], TurnSteps(parsed));
    }

    [Fact]
    public void Turn_StringArgumentsKeptByTheLoop_GoBackVerbatim_PRV050()
    {
        var stringy = """{"type":"function_call","id":"call_1","name":"read_file","arguments":"{\"path\":\"a.txt\"}"}""";
        var parsed = GeminiResponseReader.Parse(Encoding.UTF8.GetBytes(Calls(Thought, stringy))).Value.Message;

        Assert.Equal([Thought, stringy], TurnSteps(parsed));
    }
}

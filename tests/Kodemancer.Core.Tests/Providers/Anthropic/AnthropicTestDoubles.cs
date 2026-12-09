using System.Text.Encodings.Web;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Anthropic;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.ChatCompletions;
using Kodemancer.Core.Tests.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Anthropic;

/// <summary>Builds an Anthropic backend over a <see cref="ScriptedServer"/> with a manual clock and a private pacer registry.</summary>
internal sealed class AnthropicHarness
{
    public AnthropicHarness(
        SecretValue? key = null,
        TimeProvider? time = null,
        AnthropicThinkingStyle thinking = AnthropicThinkingStyle.Adaptive,
        IReadOnlyDictionary<string, int>? known = null)
    {
        Connection = AnthropicConnection.Create("conn-a", key ?? new SecretValue(AnthropicFixtures.Key), null, thinking).Value
            with { KnownMaxTokens = known ?? new Dictionary<string, int>() };
        Clock = time ?? Time;
        Pacers = new PacerRegistry(Harness.Transport, Clock);
        Backend = new AnthropicBackend(Connection, new HttpClient(Server), new AnthropicBackendOptions
        {
            Transport = Harness.Transport,
            Time = Clock,
            Pacers = Pacers,
            Relax = Relax,
            OnNotice = Notices.Add,
            OnCut = Cuts.Add,
        });
    }

    public FakeTime Time { get; } = new();

    public TimeProvider Clock { get; }

    public ScriptedServer Server { get; } = new();

    public AnthropicConnection Connection { get; }

    public PacerRegistry Pacers { get; }

    public Kodemancer.Core.Providers.Relax.RelaxMemory Relax { get; } = new();

    public AnthropicBackend Backend { get; }

    public List<TransportNotice> Notices { get; } = [];

    public List<CutDiagnosis> Cuts { get; } = [];

    public Task<Result<ModelResponse, ProviderError>> Complete(ModelRequest request) =>
        Harness.Drive(Time, Backend.CompleteAsync(request, CancellationToken.None));

    public Task<List<StreamEvent>> Stream(ModelRequest request) => Harness.Drive(Time, Collect(request));

    /// <summary>The body of request <paramref name="index"/>, parsed.</summary>
    public JsonElement Body(int index)
    {
        using var doc = JsonDocument.Parse(Server.Requests[index].Body);
        return doc.RootElement.Clone();
    }

    private async Task<List<StreamEvent>> Collect(ModelRequest request)
    {
        var events = new List<StreamEvent>();
        await foreach (var e in ((IModelBackend)Backend).StreamAsync(request, CancellationToken.None))
        {
            events.Add(e);
        }
        return events;
    }
}

/// <summary>Hand-written Messages blocks, bodies and streams (compact JSON, as the adapter stores them).</summary>
internal static class AnthropicFixtures
{
    /// <summary>Built at runtime; never a real key.</summary>
    public static readonly string Key = "sk-ant-" + "test";

    /// <summary>A signature with characters a default JSON encoder would escape (+, /).</summary>
    public const string Signature = "EqQBCkYIBRgC+sig/nature==";

    public const string Thinking = """{"type":"thinking","thinking":"Read the file first.","signature":"EqQBCkYIBRgC+sig/nature=="}""";

    public const string Redacted = """{"type":"redacted_thinking","data":"EmwKAhgBEgy+redacted/blob=="}""";

    public const string ReadUse = """{"type":"tool_use","id":"toolu_1","name":"read_file","input":{"path":"a.txt"}}""";

    public const string ListUse = """{"type":"tool_use","id":"toolu_2","name":"list_dir","input":{}}""";

    public const string UsageJson = """{"input_tokens":100,"cache_creation_input_tokens":20,"cache_read_input_tokens":300,"output_tokens":40}""";

    public static string TextBlock(string text) => $$$"""{"type":"text","text":{{{JsonSerializer.Serialize(text)}}}}""";

    /// <summary>A message body with the given blocks.</summary>
    public static string Message(string stop, string? usage, params string[] blocks) =>
        $$$"""{"id":"msg_1","type":"message","role":"assistant","model":"claude-test","content":[{{{string.Join(",", blocks)}}}],"stop_reason":"{{{stop}}}","stop_sequence":null,"usage":{{{usage ?? UsageJson}}}}""";

    public static string Text(string text) => Message("end_turn", null, TextBlock(text));

    public static string ToolUses(params string[] blocks) => Message("tool_use", null, blocks);

    public static ModelRequest Simple(string model = "claude-test") => new(model, [ChatMessage.User("hi")]);

    public static ToolDefinition Tool(string name) => ChatFixtures.Tool(name);

    // The adapter writes with relaxed escaping (a signature's '+' stays '+'), so compare the same way.
    public static string Compact(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(doc.RootElement, RelaxedJson);
    }

    private static readonly JsonSerializerOptions RelaxedJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>An SSE stream with named events, as the Messages API sends it.</summary>
    public static string Sse(params (string Name, string Data)[] events) =>
        string.Concat(events.Select(e => "event: " + e.Name + "\ndata: " + e.Data + "\n\n"));

    public static (string, string) Ev(string name, string data) => (name, data);

    public static (string, string) MessageStart(string usage = """{"input_tokens":100,"cache_creation_input_tokens":20,"cache_read_input_tokens":300,"output_tokens":1}""") =>
        Ev("message_start", $$$"""{"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"claude-test","content":[],"stop_reason":null,"usage":{{{usage}}}}}""");

    public static (string, string) BlockStart(int index, string block) =>
        Ev("content_block_start", $$$"""{"type":"content_block_start","index":{{{index}}},"content_block":{{{block}}}}""");

    public static (string, string) Delta(int index, string delta) =>
        Ev("content_block_delta", $$$"""{"type":"content_block_delta","index":{{{index}}},"delta":{{{delta}}}}""");

    public static (string, string) TextDelta(int index, string text) => Delta(index, $$$"""{"type":"text_delta","text":{{{JsonSerializer.Serialize(text)}}}}""");

    public static (string, string) BlockStop(int index) => Ev("content_block_stop", $$$"""{"type":"content_block_stop","index":{{{index}}}}""");

    public static (string, string) MessageDelta(string stop, int output = 40) =>
        Ev("message_delta", $$$"""{"type":"message_delta","delta":{"stop_reason":"{{{stop}}}","stop_sequence":null},"usage":{"output_tokens":{{{output}}}}}""");

    public static (string, string) MessageStop() => Ev("message_stop", """{"type":"message_stop"}""");

    public static (string, string) Ping() => Ev("ping", """{"type": "ping"}""");

    /// <summary>
    /// The stream of a thinking turn that calls read_file: thinking (in two deltas plus its signature),
    /// then the call with its input split into fragments. Equivalent to <see cref="ThinkingCallBody"/>.
    /// </summary>
    public static string ThinkingCallStream() => Sse(
        MessageStart(),
        BlockStart(0, """{"type":"thinking","thinking":"","signature":""}"""),
        Delta(0, """{"type":"thinking_delta","thinking":"Read the "}"""),
        Ping(),
        Delta(0, """{"type":"thinking_delta","thinking":"file first."}"""),
        Delta(0, """{"type":"signature_delta","signature":"EqQBCkYIBRgC+sig/nature=="}"""),
        BlockStop(0),
        BlockStart(1, """{"type":"tool_use","id":"toolu_1","name":"read_file","input":{}}"""),
        Delta(1, """{"type":"input_json_delta","partial_json":""}"""),
        Delta(1, """{"type":"input_json_delta","partial_json":"{\"path\": \"a."}"""),
        Delta(1, """{"type":"input_json_delta","partial_json":"txt\"}"}"""),
        BlockStop(1),
        MessageDelta("tool_use"),
        MessageStop());

    public static string ThinkingCallBody() => ToolUses(Thinking, ReadUse);
}

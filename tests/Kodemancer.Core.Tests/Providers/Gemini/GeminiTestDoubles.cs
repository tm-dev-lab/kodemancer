using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Gemini;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.ChatCompletions;
using Kodemancer.Core.Tests.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Gemini;

/// <summary>Builds a Gemini backend over a <see cref="ScriptedServer"/> with a manual clock and a private pacer registry.</summary>
internal sealed class GeminiHarness
{
    public GeminiHarness(SecretValue? key = null, TimeProvider? time = null, IReadOnlyDictionary<string, int>? known = null)
    {
        Connection = GeminiConnection.Create("conn-g", key ?? new SecretValue(GeminiFixtures.Key)).Value
            with { KnownMaxTokens = known ?? new Dictionary<string, int>() };
        Clock = time ?? Time;
        Pacers = new PacerRegistry(Harness.Transport, Clock);
        Backend = new GeminiBackend(Connection, new HttpClient(Server), new GeminiBackendOptions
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

    public GeminiConnection Connection { get; }

    public PacerRegistry Pacers { get; }

    public Kodemancer.Core.Providers.Relax.RelaxMemory Relax { get; } = new();

    public GeminiBackend Backend { get; }

    public List<TransportNotice> Notices { get; } = [];

    public List<CutDiagnosis> Cuts { get; } = [];

    public Task<Result<ModelResponse, ProviderError>> Complete(ModelRequest request) =>
        Harness.Drive(Time, Backend.CompleteAsync(request, CancellationToken.None));

    public Task<List<StreamEvent>> Stream(ModelRequest request) => Harness.Drive(Time, Collect(request));

    public void ThenStream(string sse, string? contentType = "text/event-stream") =>
        Server.Then(() => HttpReplies.Streamed(ChunkStream.Of(sse), contentType));

    /// <summary>The body of request <paramref name="index"/>, parsed.</summary>
    public JsonElement Body(int index)
    {
        using var doc = JsonDocument.Parse(Server.Requests[index].Body);
        return doc.RootElement.Clone();
    }

    /// <summary>The <c>input</c> steps of request <paramref name="index"/>, as raw JSON.</summary>
    public string[] Input(int index) => Body(index).GetProperty("input").EnumerateArray().Select(s => s.GetRawText()).ToArray();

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

/// <summary>Hand-written Interactions steps, bodies and streams (compact JSON, as the adapter stores them).</summary>
internal static class GeminiFixtures
{
    /// <summary>Built at runtime with the shape of a real key (39 chars); never a real key.</summary>
    public static readonly string Key = "AIza" + "Sy0test1fake2key3for4tests5only6abc";

    /// <summary>A signature with characters a default JSON encoder would escape (+, /).</summary>
    public const string Signature = "CsQBsig+gemini/x==";

    public const string Thought = """{"type":"thought","signature":"CsQBsig+gemini/x==","summary":[{"type":"text","text":"Read the file first."}]}""";

    public const string Bypass = """{"type":"thought","signature":"skip_thought_signature_validator"}""";

    public const string ReadCall = """{"type":"function_call","id":"call_1","name":"read_file","arguments":{"path":"a.txt"}}""";

    public const string ListCall = """{"type":"function_call","id":"call_2","name":"list_dir","arguments":{}}""";

    public const string UsageJson = """{"total_input_tokens":100,"total_cached_tokens":40,"total_output_tokens":20,"total_thought_tokens":10,"total_tool_use_tokens":5}""";

    public static string Output(string text) => $$$"""{"type":"model_output","content":[{"type":"text","text":{{{JsonSerializer.Serialize(text)}}}}]}""";

    /// <summary>An interaction body with the given steps.</summary>
    public static string Interaction(string status, string? usage, params string[] steps) =>
        $$$"""{"id":"int_1","status":"{{{status}}}","outputs":[{{{string.Join(",", steps)}}}],"usage":{{{usage ?? UsageJson}}}}""";

    public static string Text(string text) => Interaction("completed", null, Output(text));

    public static string Calls(params string[] steps) => Interaction("requires_action", null, steps);

    public static string ThoughtCallBody() => Calls(Thought, ReadCall);

    public static ModelRequest Simple(string model = "gemini-test") => new(model, [ChatMessage.User("hi")]);

    public static ToolDefinition Tool(string name) => ChatFixtures.Tool(name);

    public static OpaqueProviderItem Item(string raw) => new(ProtocolFamily.Gemini, raw);

    /// <summary>An SSE stream with named events, as the Interactions API sends it.</summary>
    public static string Sse(params (string Name, string Data)[] events) =>
        string.Concat(events.Select(e => "event: " + e.Name + "\ndata: " + e.Data + "\n\n"));

    public static (string, string) Ev(string name, string data) => (name, data);

    public static (string, string) Started() => Ev("interaction.start", """{"event_type":"interaction.start","interaction":{"id":"int_1","status":"in_progress"}}""");

    public static (string, string) StepStart(int index, string step) =>
        Ev("step.start", $$$"""{"event_type":"step.start","index":{{{index}}},"step":{{{step}}}}""");

    public static (string, string) Delta(int index, string delta) =>
        Ev("step.delta", $$$"""{"event_type":"step.delta","index":{{{index}}},"delta":{{{delta}}}}""");

    public static (string, string) TextDelta(int index, string text) => Delta(index, $$$"""{"type":"text","text":{{{JsonSerializer.Serialize(text)}}}}""");

    public static (string, string) SummaryDelta(int index, string text) =>
        Delta(index, $$$"""{"type":"thought_summary","content":{"type":"text","text":{{{JsonSerializer.Serialize(text)}}}}}""");

    public static (string, string) ArgumentsDelta(int index, string fragment) =>
        Delta(index, $$$"""{"type":"arguments_delta","arguments":{{{JsonSerializer.Serialize(fragment)}}}}""");

    public static (string, string) StepStop(int index) => Ev("step.stop", $$$"""{"event_type":"step.stop","index":{{{index}}}}""");

    public static (string, string) Completed(string status = "completed", string usage = UsageJson) =>
        Ev("interaction.completed", $$$"""{"event_type":"interaction.completed","interaction":{"id":"int_1","status":"{{{status}}}","usage":{{{usage}}}}}""");

    public static string TextStream(string text) => Sse(Started(), StepStart(0, """{"type":"model_output","content":[]}"""), TextDelta(0, text), StepStop(0), Completed());

    /// <summary>
    /// The stream of a thinking turn that calls read_file: the thought summary in two deltas plus its
    /// signature, then the call with its arguments split into fragments. Equivalent to <see cref="ThoughtCallBody"/>.
    /// </summary>
    public static string ThoughtCallStream() => Sse(
        Started(),
        StepStart(0, """{"type":"thought","signature":"","summary":[]}"""),
        SummaryDelta(0, "Read the "),
        SummaryDelta(0, "file first."),
        Delta(0, """{"type":"thought_signature","signature":"CsQBsig+gemini/x=="}"""),
        StepStop(0),
        StepStart(1, """{"type":"function_call","id":"call_1","name":"read_file","arguments":{}}"""),
        ArgumentsDelta(1, "{\"path\": \"a."),
        ArgumentsDelta(1, "txt\"}"),
        StepStop(1),
        Completed("requires_action"));
}

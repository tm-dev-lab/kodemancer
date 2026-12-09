using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.Responses;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.ChatCompletions;
using Kodemancer.Core.Tests.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.Responses;

/// <summary>Builds a Responses backend over a <see cref="ScriptedServer"/> with a manual clock and a private pacer registry.</summary>
internal sealed class ResponsesHarness
{
    public ResponsesHarness(string baseUrl = "https://api.example.test/v1", SecretValue? key = null, TimeProvider? time = null)
    {
        Connection = ResponsesConnection.Create("conn-r", baseUrl, key ?? new SecretValue("sk-" + "test")).Value;
        Clock = time ?? Time;
        Pacers = new PacerRegistry(Harness.Transport, Clock);
        Backend = new ResponsesBackend(Connection, new HttpClient(Server), new ResponsesBackendOptions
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

    public ResponsesConnection Connection { get; }

    public PacerRegistry Pacers { get; }

    public Kodemancer.Core.Providers.Relax.RelaxMemory Relax { get; } = new();

    public ResponsesBackend Backend { get; }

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

/// <summary>Hand-written Responses items and bodies (compact JSON, as a server sends them).</summary>
internal static class ResponsesFixtures
{
    /// <summary>An encrypted blob with characters a default JSON encoder would escape (+, /).</summary>
    public const string Encrypted = "gAAAAABo+enc/rypted==";

    public const string Reasoning = """{"id":"rs_1","type":"reasoning","summary":[],"encrypted_content":"gAAAAABo+enc/rypted=="}""";

    public const string ReasoningWithoutContent = """{"id":"rs_9","type":"reasoning","summary":[]}""";

    public const string ReadCall = """{"id":"fc_1","type":"function_call","status":"completed","arguments":"{\"path\":\"a.txt\"}","call_id":"call_1","name":"read_file"}""";

    public const string ReadCallWithoutId = """{"id":"fc_1","type":"function_call","status":"completed","arguments":"{\"path\":\"a.txt\"}","name":"read_file"}""";

    public const string ListCall = """{"id":"fc_2","type":"function_call","status":"completed","arguments":"{}","call_id":"call_2","name":"list_dir"}""";

    public const string UsageJson = """{"input_tokens":100,"input_tokens_details":{"cached_tokens":64},"output_tokens":20,"output_tokens_details":{"reasoning_tokens":8},"total_tokens":120}""";

    public static string Message(string text, string id = "msg_1") =>
        $$$"""{"id":"{{{id}}}","type":"message","status":"completed","role":"assistant","content":[{"type":"output_text","annotations":[],"text":{{{JsonSerializer.Serialize(text)}}}}]}""";

    /// <summary>A response object with the given output items.</summary>
    public static string Response(string status, string? incompleteReason, string? usage, params string[] items)
    {
        var details = incompleteReason is null ? "null" : $$$"""{"reason":"{{{incompleteReason}}}"}""";
        return $$$"""{"id":"resp_1","object":"response","created_at":1,"status":"{{{status}}}","error":null,"incomplete_details":{{{details}}},"model":"gpt-test","output":[{{{string.Join(",", items)}}}],"usage":{{{usage ?? "null"}}}}""";
    }

    public static string Completed(params string[] items) => Response("completed", null, UsageJson, items);

    public static string Text(string text) => Completed(Message(text));

    public static ModelRequest Simple(string model = "gpt-test") => new(model, [ChatMessage.User("hi")]);

    public static ToolDefinition Tool(string name) => ChatFixtures.Tool(name);

    public static string Compact(string json) => ChatFixtures.Compact(json);
}

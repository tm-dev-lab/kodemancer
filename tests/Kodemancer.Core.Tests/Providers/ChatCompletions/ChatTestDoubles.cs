using System.Net;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Models;
using Kodemancer.Core.Providers.ChatCompletions;
using Kodemancer.Core.Providers.Transport;
using Kodemancer.Core.Tests.Providers.Transport;

namespace Kodemancer.Core.Tests.Providers.ChatCompletions;

/// <summary>A request the fake server saw, with its body.</summary>
internal sealed record SeenRequest(Uri? Uri, Dictionary<string, string> Headers, string? ContentType, string Body);

/// <summary>Answers from a queue of hand-written replies and records every request with its body. No network.</summary>
internal sealed class ScriptedServer : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _replies = new();

    public List<SeenRequest> Requests { get; } = [];

    public ScriptedServer Then(Func<HttpResponseMessage> reply)
    {
        _replies.Enqueue(reply);
        return this;
    }

    public ScriptedServer ThenJson(HttpStatusCode status, string json, params (string Name, string Value)[] headers) =>
        Then(() => WithHeaders(HttpReplies.Json(status, json), headers));

    public ScriptedServer ThenSse(params string[] dataPayloads) =>
        Then(() => HttpReplies.Streamed(ChunkStream.Of(Sse(dataPayloads)), "text/event-stream"));

    public static string Sse(params string[] dataPayloads) => string.Concat(dataPayloads.Select(d => "data: " + d + "\n\n"));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Requests)
        {
            Requests.Add(new SeenRequest(
                request.RequestUri,
                request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase),
                request.Content?.Headers.ContentType?.MediaType,
                body));
        }
        Assert.True(_replies.Count > 0, "unexpected extra request");
        return _replies.Dequeue()();
    }

    private static HttpResponseMessage WithHeaders(HttpResponseMessage response, (string Name, string Value)[] headers)
    {
        foreach (var (name, value) in headers)
        {
            response.Headers.TryAddWithoutValidation(name, value);
        }
        return response;
    }
}

/// <summary>Builds a backend over a <see cref="ScriptedServer"/> with a manual clock and a private pacer registry.</summary>
internal sealed class Harness
{
    public Harness(string baseUrl = "https://api.example.test/v1", SecretValue? key = null, MaxTokensField? field = null)
    {
        Connection = ChatCompletionsConnection.Create("conn-1", baseUrl, key ?? new SecretValue("sk-" + "test"), field).Value;
        Pacers = new PacerRegistry(Transport, Time);
        Backend = new ChatCompletionsBackend(Connection, new HttpClient(Server), new ChatCompletionsBackendOptions
        {
            Transport = Transport,
            Time = Time,
            Pacers = Pacers,
            Relax = Relax,
            OnNotice = Notices.Add,
            OnCut = Cuts.Add,
        });
    }

    /// <summary>Request timeouts far beyond any retry wait, so the driver never fires them by accident.</summary>
    public static TransportOptions Transport { get; } = TransportOptions.Default with { RequestTimeout = TimeSpan.FromHours(1) };

    public FakeTime Time { get; } = new();

    public ScriptedServer Server { get; } = new();

    public static ChatCompletionsConnection NewConnection() =>
        ChatCompletionsConnection.Create("conn-1", "https://api.example.test/v1", new SecretValue("sk-" + "test")).Value;

    public ChatCompletionsConnection Connection { get; }

    public PacerRegistry Pacers { get; }

    public Kodemancer.Core.Providers.Relax.RelaxMemory Relax { get; } = new();

    public ChatCompletionsBackend Backend { get; }

    public List<TransportNotice> Notices { get; } = [];

    public List<CutDiagnosis> Cuts { get; } = [];

    public Task<Result<ModelResponse, ProviderError>> Complete(ModelRequest request) =>
        Drive(Time, Backend.CompleteAsync(request, CancellationToken.None));

    public Task<List<StreamEvent>> Stream(ModelRequest request) => Drive(Time, Collect(request));

    /// <summary>
    /// Runs <paramref name="task"/>, letting continuations settle in real time before each clock jump,
    /// and only jumping to timers within ten minutes (retry, throttle and pace waits; never request timeouts).
    /// </summary>
    public static async Task<T> Drive<T>(FakeTime time, Task<T> task)
    {
        for (var spins = 0; !task.IsCompleted; spins++)
        {
            Assert.True(spins < 5_000, "task did not complete");
            await Task.WhenAny(task, Task.Delay(5));
            if (task.IsCompleted)
            {
                break;
            }
            var now = time.GetUtcNow();
            if (time.NextDue is { } due && due - now <= TimeSpan.FromMinutes(10))
            {
                time.Advance(due > now ? due - now : TimeSpan.Zero);
            }
        }
        return await task;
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

internal static class ChatFixtures
{
    public static ModelRequest Simple(string model = "gpt-test") => new(model, [ChatMessage.User("hi")]);

    public static ToolDefinition Tool(string name) =>
        new(name, "Reads a file.", JsonDocument.Parse("""{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}""").RootElement);

    /// <summary>Re-serializes JSON compactly, so goldens can be written indented.</summary>
    public static string Compact(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(doc.RootElement);
    }

    public static string Text(string content, string finish = "stop") =>
        $$$"""{"id":"c1","object":"chat.completion","choices":[{"index":0,"message":{"role":"assistant","content":"{{{content}}}"},"finish_reason":"{{{finish}}}"}],"usage":{"prompt_tokens":10,"completion_tokens":2}}""";

    public static string Utf8(byte[] bytes) => Encoding.UTF8.GetString(bytes);
}

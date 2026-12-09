using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents;

/// <summary>A tool whose behavior is a delegate; registered under any name (the role matrix decides visibility).</summary>
internal sealed class ScriptedTool(string name, Func<JsonElement, ToolOutput> run, bool readOnly = true) : ITool
{
    public int Calls { get; private set; }

    public string Name => name;

    public bool IsReadOnly => readOnly;

    public ToolDefinition Definition { get; } = new(name, "scripted " + name, ToolArgs.Schema("""{"type":"object"}"""));

    public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct)
    {
        Calls++;
        return Task.FromResult(run(args));
    }
}

/// <summary>A backend that returns responses exactly as given (no id filling), recording requests.</summary>
internal sealed class RawBackend(Func<ModelRequest, int, Result<ModelResponse, ProviderError>> respond) : IModelBackend
{
    public List<ModelRequest> Requests { get; } = [];

    public Task<Result<ModelResponse, ProviderError>> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(respond(request, Requests.Count - 1));
    }
}

/// <summary>A temp workspace, the real file tools plus scripted ones, and a loop builder over the fake provider.</summary>
internal sealed class LoopHarness : IDisposable
{
    public LoopHarness(params ITool[] extra)
    {
        Parent = Path.Combine(Path.GetTempPath(), "km-loop-" + Guid.NewGuid().ToString("N"));
        Root = Path.Combine(Parent, "ws");
        Directory.CreateDirectory(Root);
        Context = ToolContext.ForWorkspace(Root);
        Registry = new ToolRegistry(FileTools.All().Concat(extra));
    }

    public string Parent { get; }

    public string Root { get; }

    public ToolContext Context { get; }

    public ToolRegistry Registry { get; }

    public List<LoopEvent> Events { get; } = [];

    public static IReadOnlyList<ChatMessage> Opening(string task = "Do the task.") =>
        [ChatMessage.System("You are a careful agent."), ChatMessage.User(task)];

    public void Write(string rel, string text)
    {
        var full = Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    public AgentLoopOptions Options(AgentRole role = AgentRole.Developer, int? maxSteps = null) => new()
    {
        Role = role,
        Model = "fake-model",
        MaxSteps = maxSteps,
        OnEvent = Events.Add,
    };

    public AgentLoop Loop(IModelBackend backend, AgentLoopOptions? options = null) =>
        new(backend, Registry, Context, options ?? Options());

    public Task<AgentLoopResult> Run(IModelBackend backend, AgentLoopOptions? options = null, CancellationToken ct = default) =>
        Loop(backend, options).RunAsync(Opening(), ct);

    /// <summary>A responder that answers every turn with one call of <paramref name="tool"/> and <paramref name="args"/>.</summary>
    public static FakeModelBackend Forever(string tool, object args) =>
        new((_, _) => ScriptedTurn.FromToolCalls([new FakeToolCall(null, tool, JsonSerializer.Serialize(args))]));

    /// <summary>The tool-result texts of a message list, by call id.</summary>
    public static Dictionary<string, ToolResultPart> Results(IEnumerable<ChatMessage> messages) =>
        messages.SelectMany(m => m.Parts.OfType<ToolResultPart>()).GroupBy(r => r.CallId).ToDictionary(g => g.Key, g => g.Last());

    public void Dispose()
    {
        try
        {
            Directory.Delete(Parent, recursive: true);
        }
        catch (IOException)
        {
            // scripts/test.sh removes the run's TMPDIR anyway.
        }
    }
}

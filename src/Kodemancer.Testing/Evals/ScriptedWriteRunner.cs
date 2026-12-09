using System.Text.Json;
using Kodemancer.Core.Models;

namespace Kodemancer.Testing.Evals;

/// <summary>
/// Test-only stand-in for the agent loop: asks the model, applies <c>write_file</c> calls
/// (<c>{"path","content"}</c>) directly, answers every call with a tool result, and stops at the
/// first response without tool calls. Any other tool is answered with an error result. Not the
/// real loop: no permissions, detectors or compaction. Paths outside the workspace are refused.
/// </summary>
public sealed class ScriptedWriteRunner : IAgentRunner
{
    public const int MaxSteps = 20;

    private static readonly ToolDefinition WriteFile = new(
        "write_file",
        "Write a whole file inside the workspace.",
        JsonDocument.Parse("""
            {"type":"object","properties":{"path":{"type":"string"},"content":{"type":"string"}},
             "required":["path","content"]}
            """).RootElement);

    public IReadOnlySet<string> Capabilities { get; } = new HashSet<string>();

    public async Task<AgentRunResult> RunAsync(string task, string workspace, IModelBackend backend, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(backend);
        var messages = new List<ChatMessage> { ChatMessage.User(task) };
        var usage = Usage.Zero;
        for (var step = 1; step <= MaxSteps; step++)
        {
            var request = new ModelRequest("fake", messages) { Tools = [WriteFile] };
            var result = await backend.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            if (!result.IsSuccess)
            {
                return new AgentRunResult(step, usage, result.Error.ToString());
            }
            var response = result.Value;
            usage += response.Usage ?? Usage.Zero;
            messages.Add(response.Message);
            if (response.Message.ToolCalls.Count == 0)
            {
                return new AgentRunResult(step, usage, null);
            }
            foreach (var call in response.Message.ToolCalls)
            {
                var (content, isError) = Apply(workspace, call);
                messages.Add(ChatMessage.ToolResult(call.Id, content, isError));
            }
        }
        return new AgentRunResult(MaxSteps, usage, "steps_exhausted");
    }

    private static (string Content, bool IsError) Apply(string workspace, ToolCallPart call)
    {
        if (call.Name != "write_file")
        {
            return ($"unknown tool: {call.Name}", true);
        }
        string? path;
        string? content;
        try
        {
            using var doc = JsonDocument.Parse(call.ArgumentsJson);
            path = doc.RootElement.GetProperty("path").GetString();
            content = doc.RootElement.GetProperty("content").GetString();
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return ($"invalid arguments: {e.Message}", true);
        }
        if (path is null || content is null || !TryResolve(workspace, path, out var full))
        {
            return ("path outside workspace", true);
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A failed write is the model's problem to see, not a harness crash (LTP-008).
            return ($"write failed: {e.Message}", true);
        }
        return ("ok", false);
    }

    internal static bool TryResolve(string workspace, string relative, out string full)
    {
        var root = Path.GetFullPath(workspace);
        full = Path.GetFullPath(Path.Combine(root, relative));
        return !Path.IsPathRooted(relative)
            && full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }
}

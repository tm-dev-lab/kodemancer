using System.Text;
using System.Text.Json;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Tools;

public sealed class ToolRegistryTests
{
    [Fact]
    public async Task Execute_UnknownToolOrBadJson_IsErrorData_LTP008()
    {
        using var ws = new TempWorkspace();
        Assert.Equal("error: unknown tool `nope`", (await ws.RunJson("nope", "{}")).Content);
        var bad = await ws.RunJson("list_dir", "{not json");
        Assert.True(bad.IsError);
        Assert.StartsWith("error: invalid arguments (JSON):", bad.Content, StringComparison.Ordinal);
        Assert.True((await ws.RunJson("list_dir", "[1]")).IsError);
    }

    [Fact]
    public async Task Execute_EmptyArguments_ReadAsEmptyObject_LTP008()
    {
        using var ws = new TempWorkspace();
        Assert.Equal("(empty)", (await ws.RunJson("list_dir", "  ")).Content);
    }

    [Fact]
    public async Task ReadOnlyView_HidesAndRefusesWriteTools_LTP039()
    {
        using var ws = new TempWorkspace();
        var ro = ws.Registry.ReadOnlyView();
        Assert.Equal(["list_dir", "read_file", "search"], ro.Definitions.Select(d => d.Name).Order().ToArray());
        var r = await ro.ExecuteAsync("write_file", "{\"path\":\"a.txt\",\"content\":\"x\"}", ws.Context, CancellationToken.None);
        Assert.Equal("error: tool `write_file` is not permitted", r.Content);
        Assert.False(File.Exists(ws.PathOf("a.txt")));
    }

    [Theory]
    [InlineData(Kodemancer.Core.Permissions.AgentRole.Architect, new[] { "list_dir", "read_file", "search" })]
    [InlineData(Kodemancer.Core.Permissions.AgentRole.Developer, new[] { "apply_patch", "list_dir", "read_file", "search", "str_replace", "write_file" })]
    [InlineData(Kodemancer.Core.Permissions.AgentRole.Reviewer, new[] { "list_dir", "read_file", "search" })]
    public void ForRole_OffersOnlyTheRoleMatrix_LTP039(Kodemancer.Core.Permissions.AgentRole role, string[] expected)
    {
        var view = new ToolRegistry(FileTools.All()).ForRole(role);
        Assert.Equal(expected, view.Definitions.Select(d => d.Name).Order().ToArray());
    }

    [Fact]
    public async Task ForRole_ArchitectWrite_IsNotPermitted_LTP039()
    {
        using var ws = new TempWorkspace();
        var r = await ws.Registry.ForRole(Kodemancer.Core.Permissions.AgentRole.Architect)
            .ExecuteAsync("write_file", "{\"path\":\"a.txt\",\"content\":\"x\"}", ws.Context, CancellationToken.None);
        Assert.Equal("error: tool `write_file` is not permitted", r.Content);
        Assert.False(File.Exists(ws.PathOf("a.txt")));
    }

    [Fact]
    public void Definitions_HaveStableNamesAndObjectSchemas_LTP039()
    {
        var registry = new ToolRegistry(FileTools.All());
        Assert.Equal(
            ["apply_patch", "list_dir", "read_file", "search", "str_replace", "write_file"],
            registry.Definitions.Select(d => d.Name).Order().ToArray());
        foreach (var d in registry.Definitions)
        {
            Assert.Equal("object", d.ParametersSchema.GetProperty("type").GetString());
            Assert.False(d.ParametersSchema.GetProperty("additionalProperties").GetBoolean());
            Assert.False(string.IsNullOrWhiteSpace(d.Description));
        }
        var req = registry.Definitions.Single(d => d.Name == "str_replace").ParametersSchema.GetProperty("required");
        Assert.Equal(["path", "old", "new"], req.EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task Execute_HugeOutput_IsCutHeadAndTail_LTP031_LTP032()
    {
        using var ws = new TempWorkspace();
        var registry = new ToolRegistry([new BigTool()]);
        var r = await registry.ExecuteAsync("big", "{}", ws.Context, CancellationToken.None);
        Assert.StartsWith("HEAD", r.Content, StringComparison.Ordinal);
        Assert.EndsWith("TAIL", r.Content, StringComparison.Ordinal);
        Assert.Contains("[output cut: ", r.Content, StringComparison.Ordinal);
        Assert.Contains("the full output was not stored]", r.Content, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(r.Content) < (16 * 1024) + 200);
    }

    [Fact]
    public void HeadTail_SplitsOneFifthHeadOnUtf8Boundaries_LTP032()
    {
        var text = new string('é', 1000);
        var cut = OutputCap.HeadTail(text, 100);
        var parts = cut.Split('\n');
        Assert.Equal(3, parts.Length);
        Assert.Equal(new string('é', 10), parts[0]);
        Assert.Equal(new string('é', 40), parts[2]);
        Assert.Equal("[output cut: 1900 of 2000 bytes omitted here; the full output was not stored]", parts[1]);
        Assert.Equal("short", OutputCap.HeadTail("short", 100));
    }

    [Fact]
    public void Truncate_CapsAtLimitOnCharBoundary_LTP050()
    {
        var cut = OutputCap.Truncate(new string('é', 40_000), 64 * 1024);
        Assert.EndsWith("\n[output truncated at 64 KiB]", cut, StringComparison.Ordinal);
        Assert.Equal(32 * 1024, cut.IndexOf('\n', StringComparison.Ordinal));
    }

    [Fact]
    public async Task WriteFile_LoneSurrogateEscape_IsErrorAndTargetUntouched_LTP008()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "old");
        Assert.False((await ws.Run("read_file", new { path = "a.txt" })).IsError);
        var r = await ws.RunJson("write_file", "{\"path\":\"a.txt\",\"content\":\"\\ud83d\"}");
        Assert.True(r.IsError);
        Assert.Equal("error: field `content` is not valid text (invalid UTF-16 escape)", r.Content);
        Assert.Equal("old", ws.Read("a.txt"));
        var p = await ws.RunJson("write_file", "{\"path\":\"\\ud83d\",\"content\":\"x\"}");
        Assert.Equal("error: field `path` is not valid text (invalid UTF-16 escape)", p.Content);
        var n = await ws.RunJson("read_file", "{\"path\":\"a.txt\",\"start_line\":\"\\udc00\"}");
        Assert.Equal("error: field `start_line` is not valid text (invalid UTF-16 escape)", n.Content);
    }

    [Fact]
    public async Task Execute_UnexpectedToolException_IsErrorDataLoggedOnce_LTP008()
    {
        using var ws = new TempWorkspace();
        var logged = new List<string>();
        var registry = new ToolRegistry([new ThrowingTool(new InvalidOperationException("boom"))])
        {
            OnUnexpectedError = (tool, ex) => logged.Add(tool + ":" + ex.Message),
        };
        var r = await registry.ExecuteAsync("throw", "{}", ws.Context, CancellationToken.None);
        Assert.True(r.IsError);
        Assert.Equal("error: tool `throw` failed unexpectedly (InvalidOperationException): boom", r.Content);
        Assert.Equal(["throw:boom"], logged);
    }

    [Fact]
    public async Task Execute_CancelledToken_PropagatesCancellation_LTP008()
    {
        using var ws = new TempWorkspace();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var logged = 0;
        var registry = new ToolRegistry([new ThrowingTool(new OperationCanceledException(cts.Token))])
        {
            OnUnexpectedError = (_, _) => logged++,
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => registry.ExecuteAsync("throw", "{}", ws.Context, cts.Token));
        Assert.Equal(0, logged);
    }

    [Fact]
    public async Task Execute_CancellationWithoutCancelledToken_IsErrorData_LTP008()
    {
        using var ws = new TempWorkspace();
        var registry = new ToolRegistry([new ThrowingTool(new OperationCanceledException("inner timeout"))])
        {
            OnUnexpectedError = (_, _) => { },
        };
        var r = await registry.ExecuteAsync("throw", "{}", ws.Context, CancellationToken.None);
        Assert.True(r.IsError);
    }

    private sealed class ThrowingTool(Exception error) : ITool
    {
        public string Name => "throw";

        public bool IsReadOnly => true;

        public Kodemancer.Core.Models.ToolDefinition Definition { get; } =
            new("throw", "test", JsonDocument.Parse("{\"type\":\"object\"}").RootElement);

        public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct) => throw error;
    }

    private sealed class BigTool : ITool
    {
        public string Name => "big";

        public bool IsReadOnly => true;

        public Kodemancer.Core.Models.ToolDefinition Definition { get; } =
            new("big", "test", JsonDocument.Parse("{\"type\":\"object\"}").RootElement);

        public Task<ToolOutput> ExecuteAsync(JsonElement args, ToolContext ctx, CancellationToken ct) =>
            Task.FromResult(ToolOutput.Ok("HEAD" + new string('m', 100_000) + "TAIL"));
    }
}

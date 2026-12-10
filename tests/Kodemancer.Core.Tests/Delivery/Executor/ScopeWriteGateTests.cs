using System.Text.Json;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Delivery.Executor;

/// <summary>M2-07 scope gate on <see cref="IWriteGate"/> (LTP-041, LTP-042, DLV-024).</summary>
public sealed class ScopeWriteGateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("km-scope-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static async Task<WriteGateDecision> Check(IReadOnlyList<string> scope, string path, string? real = null) =>
        await new ScopeWriteGate(scope).CheckWriteAsync(new WriteGateRequest("write_file", path, "task scope") { RealRelativePath = real }, default);

    [Theory]
    [InlineData("src/**", "src/a/b.txt", true)]
    [InlineData("src/**", "test/a.txt", false)]
    [InlineData("src/*.txt", "src/a.txt", true)]
    [InlineData("src/*.txt", "src/sub/a.txt", false)]
    [InlineData("README.md", "README.md", true)]
    [InlineData("README.md", "docs/README.md", false)] // anchored at the root, not "any README.md"
    [InlineData("/docs/**", "docs/x.md", true)]
    public async Task Check_Globs_AreAnchoredAtTheRoot_LTP042(string glob, string path, bool allowed)
    {
        Assert.Equal(allowed, (await Check([glob], path)).Allowed);
    }

    [Fact]
    public async Task Check_OutsideScope_PointsToNeedsScope_Q9()
    {
        var d = await Check(["src/**"], "lib/x.txt");

        Assert.False(d.Allowed);
        Assert.Contains("outside the task scope (`src/**`)", d.Reason, StringComparison.Ordinal);
        Assert.Contains("needs_scope", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_RealPathOutsideScope_IsRefused_LTP041()
    {
        Assert.False((await Check(["src/**"], "src/link/x.txt", real: "lib/x.txt")).Allowed);
    }

    [Theory]
    [InlineData(".kodemancer/specs/S1/tasks/T1.md")]
    [InlineData(".Kodemancer/state/S1.json")]
    public async Task Check_AppFolder_IsRefusedInEveryScope_DLV024(string path)
    {
        var d = await Check(["**"], path);

        Assert.False(d.Allowed);
        Assert.Contains("only the app writes", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_EmptyScope_RefusesEverything()
    {
        Assert.False((await Check([], "a.txt")).Allowed);
    }

    [Fact]
    public async Task WriteFile_OutsideScope_IsAPlainErrorAndWritesNothing_LTP018()
    {
        var ctx = ToolContext.ForWorkspace(_root);
        ctx.ScopeGate = new ScopeWriteGate(["src/**"]);
        using var args = JsonDocument.Parse("""{"path":"lib/x.txt","content":"x"}""");

        var output = await new WriteFileTool().ExecuteAsync(args.RootElement, ctx, default);

        Assert.True(output.IsError);
        Assert.False(output.PermissionDenied);
        Assert.False(File.Exists(Path.Combine(_root, "lib", "x.txt")));
    }

    [Fact]
    public async Task EditTools_OutsideScope_AreRefusedAndInsideAllowed()
    {
        File.WriteAllText(Path.Combine(_root, "a.txt"), "old\n");
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "b.txt"), "old\n");
        var ctx = ToolContext.ForWorkspace(_root);
        ctx.ScopeGate = new ScopeWriteGate(["src/**"]);
        using var outside = JsonDocument.Parse("""{"path":"a.txt","old":"old","new":"new"}""");
        using var inside = JsonDocument.Parse("""{"path":"src/b.txt","old":"old","new":"new"}""");

        var refused = await EditTool.StrReplace().ExecuteAsync(outside.RootElement, ctx, default);
        var applied = await EditTool.ApplyPatch().ExecuteAsync(inside.RootElement, ctx, default);

        Assert.True(refused.IsError);
        Assert.Equal("old\n", File.ReadAllText(Path.Combine(_root, "a.txt")));
        Assert.False(applied.IsError, applied.Content);
        Assert.Equal("new\n", File.ReadAllText(Path.Combine(_root, "src", "b.txt")));
    }
}

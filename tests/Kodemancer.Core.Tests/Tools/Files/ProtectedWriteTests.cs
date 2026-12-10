using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Tools.Files;

/// <summary>M1-20: file tools ask the human once before changing a protected path (LTP-041, LTP-082, market audit).</summary>
public sealed class ProtectedWriteTests
{
    private sealed class FakeWriteGate(bool approve) : IWriteGate
    {
        public List<WriteGateRequest> Requests { get; } = [];

        public ValueTask<WriteGateDecision> CheckWriteAsync(WriteGateRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return ValueTask.FromResult(approve ? WriteGateDecision.Allow : WriteGateDecision.Deny("denied by the human"));
        }
    }

    private static FakeWriteGate Gate(TempWorkspace ws, bool approve)
    {
        var gate = new FakeWriteGate(approve);
        ws.Context.WriteGate = gate;
        return gate;
    }

    public static TheoryData<string, string> Protected => new()
    {
        { ".kodemancer/commands.json", ".kodemancer" },
        { ".vscode/tasks.json", ".vscode" },
        { ".husky/pre-commit", ".husky" },
        { ".gitmodules", ".gitmodules" },
        { ".github/workflows/ci.yml", ".github/workflows" },
        { "sub/.vscode/settings.json", ".vscode" },
    };

    [Theory]
    [MemberData(nameof(Protected))]
    public async Task WriteFile_ProtectedPath_AsksOnceAndWritesWhenApproved_M1_20(string path, string entry)
    {
        using var ws = new TempWorkspace();
        var gate = Gate(ws, approve: true);
        var r = await ws.Run("write_file", new { path, content = "x" });
        Assert.False(r.IsError, r.Content);
        Assert.Equal("x", ws.Read(path));
        var asked = Assert.Single(gate.Requests);
        Assert.Equal(new WriteGateRequest("write_file", path, "protected path: " + entry), asked);
    }

    [Theory]
    [MemberData(nameof(Protected))]
    public async Task WriteFile_ProtectedPathDenied_DoesNotWriteAndIsADenial_LTP018(string path, string entry)
    {
        using var ws = new TempWorkspace();
        var gate = Gate(ws, approve: false);
        var r = await ws.Run("write_file", new { path, content = "x" });
        Assert.True(r.IsError);
        Assert.True(r.PermissionDenied);
        Assert.False(File.Exists(ws.PathOf(path)));
        Assert.EndsWith(entry, Assert.Single(gate.Requests).Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("str_replace")]
    [InlineData("apply_patch")]
    public async Task Edit_ProtectedPath_AsksAndHonoursTheAnswer_M1_20(string tool)
    {
        using var ws = new TempWorkspace();
        foreach (var path in new[] { ".kodemancer/a.json", ".vscode/a.json", ".husky/pre-push", ".gitmodules", ".github/workflows/a.yml" })
        {
            ws.Write(path, "old\n");
            var deny = Gate(ws, approve: false);
            var denied = await ws.Run(tool, new { path, old = "old", @new = "new" });
            Assert.True(denied.PermissionDenied, path);
            Assert.Equal("old\n", ws.Read(path));
            Assert.Equal(tool, Assert.Single(deny.Requests).Tool);

            var allow = Gate(ws, approve: true);
            var ok = await ws.Run(tool, new { path, old = "old", @new = "new" });
            Assert.False(ok.IsError, ok.Content);
            Assert.Equal("new\n", ws.Read(path));
            Assert.Single(allow.Requests);
        }
    }

    [Theory]
    [InlineData(".VSCode/tasks.json", ".vscode")]
    [InlineData(".GitHub/Workflows/ci.yml", ".github/workflows")]
    [InlineData(".GITMODULES", ".gitmodules")]
    [InlineData("VSCODE~1/tasks.json", ".vscode")]
    [InlineData("GITHUB~1/workflows/ci.yml", ".github/workflows")]
    [InlineData("KODEMA~1/x.json", ".kodemancer")]
    public async Task WriteFile_CaseAndShortNameVariants_Ask_LTP041(string path, string entry)
    {
        using var ws = new TempWorkspace();
        var gate = Gate(ws, approve: false);
        var r = await ws.Run("write_file", new { path, content = "x" });
        Assert.True(r.PermissionDenied, r.Content);
        Assert.Equal("protected path: " + entry, Assert.Single(gate.Requests).Reason);
    }

    [Fact]
    public async Task WriteFile_LinkIntoWorkflows_AsksForTheRealTarget_LTP040()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf(".github/workflows"));
        if (!TempWorkspace.TryLink(ws.PathOf("ci"), ws.PathOf(".github/workflows"), directory: true))
        {
            return; // Windows without the symlink privilege; the real-path check is the same code.
        }
        var gate = Gate(ws, approve: false);
        var r = await ws.Run("write_file", new { path = "ci/deploy.yml", content = "x" });
        Assert.True(r.PermissionDenied, r.Content);
        Assert.Equal(new WriteGateRequest("write_file", "ci/deploy.yml", "protected path: .github/workflows"), Assert.Single(gate.Requests));
        Assert.False(File.Exists(ws.PathOf(".github/workflows/deploy.yml")));
    }

    [Theory]
    [InlineData("src/a.txt")]
    [InlineData(".github/dependabot.yml")]
    [InlineData("vscode/a.json")]
    [InlineData("docs/HEAD~1.md")]
    public async Task WriteFile_NormalPath_DoesNotAsk_M1_20(string path)
    {
        using var ws = new TempWorkspace();
        var gate = Gate(ws, approve: false);
        var r = await ws.Run("write_file", new { path, content = "x" });
        Assert.False(r.IsError, r.Content);
        Assert.Empty(gate.Requests);
    }

    [Fact]
    public async Task WriteFile_Git_IsStillRefusedWithoutAsking_LTP041()
    {
        using var ws = new TempWorkspace();
        var gate = Gate(ws, approve: true);
        var r = await ws.Run("write_file", new { path = ".git/config", content = "x" });
        Assert.True(r.IsError);
        Assert.False(r.PermissionDenied);
        Assert.Contains("inside .git", r.Content, StringComparison.Ordinal);
        Assert.Empty(gate.Requests);
    }

    [Fact]
    public async Task WriteFile_NoHuman_DeniesProtectedWrites_M1_20()
    {
        // Eval harness and any context without a human: the default write gate.
        using var ws = new TempWorkspace();
        var r = await ws.Run("write_file", new { path = ".vscode/tasks.json", content = "x" });
        Assert.True(r.PermissionDenied);
        Assert.Contains("protected path: .vscode", r.Content, StringComparison.Ordinal);
        Assert.False(File.Exists(ws.PathOf(".vscode/tasks.json")));
    }
}

using System.Text;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Spill;
using Kodemancer.Core.Models;
using Kodemancer.Core.Tools;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents.Spill;

/// <summary>LTP-031..LTP-034: response budget, head/tail cut, the stored copy and where it may be seen.</summary>
public sealed class SpillTests : IDisposable
{
    private static readonly string Big = string.Concat(Enumerable.Range(0, 2000).Select(i => $"line {i:D5} of the output\n"));

    private readonly LoopHarness _h = new(new ScriptedTool("run_command", _ => ToolOutput.Ok("exit: 1\n" + Big), readOnly: false));

    public void Dispose() => _h.Dispose();

    [Fact]
    public void Allocate_KeepsSmallWholeAndSplitsTheRest_LTP031()
    {
        Assert.Equal([100, 16 * 1024, 16 * 1024], ResponseBudget.Allocate([100, 20_000, 30_000]));
        Assert.Equal([100, 12_263, 12_263, 12_263, 12_263], ResponseBudget.Allocate([100, 40_000, 40_000, 40_000, 40_000]));
        var seven = ResponseBudget.Allocate(Enumerable.Repeat(40_000, 7).ToArray());
        Assert.Equal(7_021 + 5, seven[0]); // 49 152 = 7 x 7 021 + 5: spare bytes go to the first
        Assert.All(seven.Skip(1), s => Assert.Equal(7_021, s));
    }

    [Fact]
    public void Allocate_EveryResultGetsAtLeastOneKiB_LTP031()
    {
        var shares = ResponseBudget.Allocate(Enumerable.Repeat(16_000, 60).ToArray());

        Assert.All(shares, s => Assert.Equal(1024, s));
        Assert.Equal([0, 500], ResponseBudget.Allocate([0, 500]));
    }

    [Fact]
    public void HeadTail_KeepsOneFifthHeadAndTheTailWithPathAndTotal_LTP032()
    {
        var cut = OutputCap.HeadTail(Big, 10_000, ".kodemancer-outputs/s/1.txt");

        var total = Encoding.UTF8.GetByteCount(Big);
        Assert.StartsWith(Big[..1000], cut, StringComparison.Ordinal);
        Assert.EndsWith(Big[^8000..], cut, StringComparison.Ordinal);
        Assert.Contains($"[output cut: {total - 10_000} of {total} bytes omitted here; the full output ({total} bytes, 2000 lines) is at .kodemancer-outputs/s/1.txt and can be read by line ranges]", cut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_LargeOutput_IsStoredReadableAndPrivate_LTP033_LTP034()
    {
        using var store = new FileOutputSpillStore(_h.Context.Sandbox.Root, "developer:T01/1");
        string? stored = null;
        var backend = new FakeModelBackend((r, i) =>
        {
            if (i == 0)
            {
                return ScriptedTurn.FromToolCalls([new FakeToolCall(null, "run_command", """{"command":"dotnet test"}""")]);
            }
            var content = ((ToolResultPart)r.Messages[^1].Parts[0]).Content;
            stored ??= Kodemancer.Core.Agents.Context.CompactionNote.StoredPath(content);
            return i == 1
                ? ScriptedTurn.FromToolCalls([new FakeToolCall(null, "read_file", $$"""{"path":"{{stored}}","start_line":1000,"max_lines":2}""")])
                : ScriptedTurn.FromText("done");
        });
        string? folder = null;
        var options = _h.Options() with
        {
            Spill = store,
            OnEvent = e =>
            {
                _h.Events.Add(e);
                folder ??= store.Directory;
            },
        };

        var result = await _h.Run(backend, options);

        Assert.Equal(".kodemancer-outputs/developer-T01-1/1.txt", stored);
        var results = LoopHarness.Results(result.History).Values.ToList();
        Assert.StartsWith("exit: 1\nline 00000", results[0].Content, StringComparison.Ordinal);
        Assert.EndsWith("line 01999 of the output\n", results[0].Content, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(results[0].Content) < 17 * 1024);
        Assert.Equal("lines 1000 to 1001 of 2001\nline 00998 of the output\nline 00999 of the output\n", results[1].Content);
        Assert.Contains(_h.Events, e => e is LoopEvent.Spilled { StoredAt: not null });
        Assert.NotNull(folder);
        Assert.False(Directory.Exists(folder)); // deleted at the end of the session
        Assert.Equal("*\n", File.ReadAllText(Path.Combine(_h.Root, ".kodemancer-outputs", ".gitignore")));
    }

    [Fact]
    public async Task RunAsync_WithoutStore_CutSaysNotStored_LTP032()
    {
        var backend = FakeScript.Create().ToolCall("run_command", new { command = "x" }).Text("done").Build();

        var result = await _h.Run(backend);

        Assert.Contains("the full output was not stored]", LoopHarness.Results(result.History).Values.Single().Content, StringComparison.Ordinal);
    }

    [Fact]
    public void Store_PrivateFilesAndSessionDirs_LTP033()
    {
        using var a = new FileOutputSpillStore(_h.Context.Sandbox.Root, "same");
        using var b = new FileOutputSpillStore(_h.Context.Sandbox.Root, "same");

        var pa = a.Store("one");
        var pb = b.Store("two");

        Assert.Equal(".kodemancer-outputs/same/1.txt", pa);
        Assert.Equal(".kodemancer-outputs/same-2/1.txt", pb);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(_h.Root, pa!)));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(a.Directory!));
        }
    }

    [Theory]
    [InlineData("developer:T01:1", "developer-T01-1")]
    [InlineData("", "session")]
    [InlineData("::", "session")]
    [InlineData("über_ok", "-ber_ok")]
    public void SanitizeName_KeepsAsciiLettersDigitsUnderscore_LTP033(string id, string expected)
    {
        Assert.Equal(expected, FileOutputSpillStore.SanitizeName(id));
        Assert.Equal(80, FileOutputSpillStore.SanitizeName(new string('a', 200)).Length);
    }

    [Fact]
    public void Store_SymlinkedOutputsDir_IsRefusedAndStopsTrying_LTP033()
    {
        var outside = Path.Combine(_h.Parent, "elsewhere");
        Directory.CreateDirectory(outside);
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(_h.Root, ".kodemancer-outputs"), outside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // Windows without the symlink privilege: nothing to prove here
        }
        using var store = new FileOutputSpillStore(_h.Context.Sandbox.Root, "s");

        Assert.Null(store.Store("x"));
        Assert.Null(store.Store("y"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(outside));
    }

    [Fact]
    public void Dispose_LinkedWorktree_KeepsTheFolder_LTP033()
    {
        File.WriteAllText(Path.Combine(_h.Root, ".git"), "gitdir: /elsewhere/.git/worktrees/x");
        var store = new FileOutputSpillStore(_h.Context.Sandbox.Root, "s");
        store.Store("x");
        var dir = store.Directory!;

        store.Dispose();

        Assert.True(Directory.Exists(dir));
    }

    [Fact]
    public async Task SearchAndListDir_SkipStoredOutputs_LTP034()
    {
        using var store = new FileOutputSpillStore(_h.Context.Sandbox.Root, "s");
        store.Store("needle in the stored output");
        _h.Write("src/a.txt", "needle here");

        var search = await _h.Registry.ExecuteAsync("search", """{"pattern":"needle"}""", _h.Context, CancellationToken.None);
        var list = await _h.Registry.ExecuteAsync("list_dir", "{}", _h.Context, CancellationToken.None);

        Assert.Equal("src/a.txt:1: needle here", search.Content);
        Assert.Equal("src/", list.Content);
    }
}

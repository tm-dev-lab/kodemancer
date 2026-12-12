using Kodemancer.Core.Agents;
using Kodemancer.Core.Tools;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Agents;

/// <summary>M3-22j: a tool call says it starts before it runs (the Board's current step); only a command carries its (redacted) line.</summary>
public sealed class ToolStartedTests : IDisposable
{
    private readonly ScriptedTool _cmd = new("run_command", a => ToolOutput.Ok("exit: 0"), readOnly: false);
    private readonly LoopHarness _h;

    public ToolStartedTests() => _h = new LoopHarness(_cmd);

    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task RunAsync_ToolCall_StartsBeforeItIsCalled()
    {
        _h.Write("a.txt", "x");
        var key = "sk-" + "test" + "0123456789abcdefghij0123456789";
        var backend = FakeScript.Create()
            .ToolCalls(new FakeToolCall("r", "read_file", """{"path":"a.txt"}"""), new FakeToolCall("c", "run_command", $$"""{"command":"npm test --token {{key}}"}"""))
            .Text("done").Build();

        await _h.Run(backend);

        var tools = _h.Events.Where(e => e is LoopEvent.ToolStarted or LoopEvent.ToolCalled)
            .Select(e => e is LoopEvent.ToolStarted s ? "start " + s.CallId : "called " + ((LoopEvent.ToolCalled)e).CallId).ToList();
        Assert.Equal(["start r", "called r", "start c", "called c"], tools);
        var started = _h.Events.OfType<LoopEvent.ToolStarted>().ToList();
        Assert.Null(started[0].Command);
        Assert.StartsWith("npm test", started[1].Command, StringComparison.Ordinal);
        Assert.DoesNotContain(key, started[1].Command, StringComparison.Ordinal);
    }
}

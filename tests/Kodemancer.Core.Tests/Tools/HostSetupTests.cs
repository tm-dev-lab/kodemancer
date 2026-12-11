using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tests.Agents;
using Kodemancer.Core.Tests.Tools.Commands;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Core.Tests.Tools;

/// <summary>Decision Log Q2 (LTP-058 Kodemancer override): elevation becomes a host-setup request the user performs.</summary>
public sealed class HostSetupTests
{
    private const string Valid =
        """{"what":"a system package","why":"the build links against it","origin":"build log: lib not found","commands":["installer add pkg"],"scope":"machine","verify_command":"pkg --version"}""";

    private static readonly string Root = new PathSandbox(Path.GetTempPath()).Root;

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    private static string WithVerify(string verify) => Valid.Replace("\"pkg --version\"", JsonSerializer.Serialize(verify), StringComparison.Ordinal);

    [Fact]
    public void Parse_Valid_IsTypedRequest_Q2()
    {
        var r = RequestHostSetupTool.Parse(Json(Valid), Root);
        Assert.True(r.TryGetValue(out var req), r.IsSuccess ? null : r.Error);
        Assert.Equal("a system package", req.What);
        Assert.Equal(HostSetupScope.Machine, req.Scope);
        Assert.Equal("machine", req.ScopeCode);
        Assert.Equal(["installer add pkg"], req.Commands);
        Assert.Equal("pkg --version", req.VerifyCommand);
        Assert.Equal("build log: lib not found", req.Origin);
    }

    [Theory]
    [InlineData("""{"what":"x","why":"y","origin":"o","commands":["c"],"scope":"root","verify_command":"v"}""", "scope")]
    [InlineData("""{"what":"x","why":"y","origin":"o","commands":[],"scope":"user","verify_command":"v"}""", "commands")]
    [InlineData("""{"what":"x","why":"y","origin":"o","commands":[" "],"scope":"user","verify_command":"v"}""", "commands")]
    [InlineData("""{"what":"x","why":"y","origin":"o","commands":"c","scope":"user","verify_command":"v"}""", "commands")]
    [InlineData("""{"what":"","why":"y","origin":"o","commands":["c"],"scope":"user","verify_command":"v"}""", "what")]
    [InlineData("""{"what":"x","why":"y","origin":"o","commands":["c"],"scope":"user"}""", "verify_command")]
    [InlineData("""{"what":"x","why":"y","commands":["c"],"scope":"user","verify_command":"v"}""", "origin")]
    public void Parse_Invalid_IsModelFacingError_LTP008(string json, string field)
    {
        var r = RequestHostSetupTool.Parse(Json(json), Root);
        Assert.False(r.IsSuccess);
        Assert.Contains(field, r.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("node -v && npm -v", ProofCodes.ShellOperator)]
    [InlineData("cmd /c node -v", ProofCodes.ShellWrapper)]
    [InlineData("bash -c \"node -v\"", ProofCodes.ShellWrapper)]
    [InlineData("sudo node -v", ProofCodes.DeniedCommand)]
    [InlineData("tool ../outside/x", ProofCodes.OutsideWorkspace)]
    public void Parse_VerifySetupDoneWouldRefuse_IsModelFacingError_F01(string verify, string code)
    {
        var r = RequestHostSetupTool.Parse(Json(WithVerify(verify)), Root);

        Assert.False(r.IsSuccess);
        Assert.Contains("verify_command", r.Error, StringComparison.Ordinal);
        Assert.Contains(code, r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_VerifyDeniedByProjectPolicy_IsRefused_F01()
    {
        var policy = new CommandPolicy(denied: ["pkg *"]);

        var r = RequestHostSetupTool.Parse(Json(Valid), Root, policy);

        Assert.False(r.IsSuccess);
        Assert.Contains(ProofCodes.DeniedCommand, r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_VerifyProgramNotInstalledYet_IsAccepted_F01()
    {
        var r = RequestHostSetupTool.Parse(Json(WithVerify("km-not-installed-" + Guid.NewGuid().ToString("N") + " --version")), Root);

        Assert.True(r.IsSuccess, r.IsSuccess ? null : r.Error);
    }

    [Fact]
    public void Parse_VerifyHoldsSecret_IsRefusedWithoutEchoingIt_F03()
    {
        var token = "sk-" + "abcdefghijklmnopqrstuvwxyz123456";

        var r = RequestHostSetupTool.Parse(Json(WithVerify("tool --token " + token)), Root);

        Assert.False(r.IsSuccess);
        Assert.Contains("secret", r.Error, StringComparison.Ordinal);
        Assert.DoesNotContain(token, r.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_RefusedVerify_IsAnErrorAndTheRunContinues_F01()
    {
        using var h = new LoopHarness(new RequestHostSetupTool());
        var backend = FakeScript.Create()
            .ToolCalls(new FakeToolCall("h", RequestHostSetupTool.ToolName, WithVerify("cmd /c node -v")))
            .Text("done")
            .Build();

        var result = await h.Run(backend);

        Assert.Equal(new LoopOutcome.Final("done"), result.Outcome);
    }

    /// <summary>
    /// M3-11 (owner Q5): the commands are written for the administrator terminal the app opens, Windows PowerShell 5.1, in one
    /// line of tool text; the whole description stays short (it is sent with every executor turn).
    /// </summary>
    [Fact]
    public void Definition_NamesWindowsPowerShell51_AndStaysShort_M311()
    {
        var description = new RequestHostSetupTool().Definition.Description;
        Assert.Contains("Windows PowerShell 5.1", description, StringComparison.Ordinal);
        Assert.Equal(2, description.Split("PowerShell").Length); // named once
        Assert.InRange(description.Length, 1, 520);
    }

    [Fact]
    public void ForRole_OnlyDeveloperGetsTheTool_LTP039()
    {
        var reg = new ToolRegistry([new RequestHostSetupTool()]);
        Assert.Contains(reg.ForRole(AgentRole.Developer).Definitions, d => d.Name == RequestHostSetupTool.ToolName);
        Assert.DoesNotContain(reg.ForRole(AgentRole.Reviewer).Definitions, d => d.Name == RequestHostSetupTool.ToolName);
        Assert.DoesNotContain(reg.ForRole(AgentRole.Architect).Definitions, d => d.Name == RequestHostSetupTool.ToolName);
    }

    [Fact]
    public async Task RunAsync_ValidRequest_EndsWithHostSetupNeeded_RestNotExecuted_Q2()
    {
        var other = new ScriptedTool("run_command", _ => ToolOutput.Ok("exit: 0"), readOnly: false);
        using var h = new LoopHarness(new RequestHostSetupTool(), other);
        var backend = FakeScript.Create()
            .ToolCalls(new FakeToolCall("h", RequestHostSetupTool.ToolName, Valid), new FakeToolCall("c", "run_command", """{"command":"x"}"""))
            .Text("never")
            .Build();
        var result = await h.Run(backend);
        var outcome = Assert.IsType<LoopOutcome.HostSetupNeeded>(result.Outcome);
        Assert.Equal("host_setup_needed", outcome.StopCode);
        Assert.Equal("a system package", outcome.Request.What);
        Assert.Equal(0, other.Calls);
        Assert.Equal(1, result.Steps); // no summary call: it is not an exhaustion
    }

    [Fact]
    public async Task RunAsync_InvalidRequest_IsAnErrorAndTheRunContinues_LTP008()
    {
        using var h = new LoopHarness(new RequestHostSetupTool());
        var backend = FakeScript.Create()
            .ToolCalls(new FakeToolCall("h", RequestHostSetupTool.ToolName, """{"what":"x"}"""))
            .Text("done")
            .Build();
        var result = await h.Run(backend);
        Assert.Equal(new LoopOutcome.Final("done"), result.Outcome);
    }

    [Fact]
    public void StartFailure_Error740_GivesElevationGuidance_Q2()
    {
        var text = ElevationGuidance.StartFailure("setup.exe", "The requested operation requires elevation.", 740);
        Assert.Contains("per-user install", text, StringComparison.Ordinal);
        Assert.Contains("request_host_setup", text, StringComparison.Ordinal);
        Assert.Equal("could not start `x`: nope (error 2)", ElevationGuidance.StartFailure("x", "nope", 2));
    }

    [Fact]
    public async Task Execute_StartFailure740_IsPlainErrorNotDenial_LTP018()
    {
        using var ws = new TempWorkspace();
        var runner = new FailingRunner(ElevationGuidance.StartFailure("echo", "elevation", 740));
        var reg = new ToolRegistry([new RunCommandTool(runner, ShellKit.Gate, ShellKit.Options())]);
        var r = await reg.ExecuteAsync("run_command", """{"command":"echo x"}""", ws.Context, CancellationToken.None);
        Assert.True(r.IsError);
        Assert.False(r.PermissionDenied);
        Assert.Contains("request_host_setup", r.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Execute_GateRefusal_IsPlainErrorNotDenial_LTP058_LTP018()
    {
        using var ws = new TempWorkspace();
        var reg = new ToolRegistry([new RunCommandTool(new FailingRunner("unused"), new RefusingGate(), ShellKit.Options())]);
        var r = await reg.ExecuteAsync("run_command", """{"command":"echo x"}""", ws.Context, CancellationToken.None);
        Assert.True(r.IsError);
        Assert.False(r.PermissionDenied);
    }

    [Fact]
    public void Format_SilentTimeout_HintsAtHiddenElevationPrompt_Q2()
    {
        var limits = new ResourceLimits(1024 * ResourceLimits.MiB, 64);
        CommandResult Timed(string stdout, long bytes) => new()
        {
            Termination = CommandTermination.TimedOut, Stdout = stdout, StdoutBytes = bytes,
            Timeout = TimeSpan.FromSeconds(300), Duration = TimeSpan.FromSeconds(300), Limits = limits,
        };
        Assert.EndsWith(ElevationGuidance.SilentTimeoutHint, CommandOutputFormatter.Format(Timed(string.Empty, 0)), StringComparison.Ordinal);
        Assert.DoesNotContain("elevation", CommandOutputFormatter.Format(Timed("working\n", 8)), StringComparison.Ordinal);
    }

    private sealed class FailingRunner(string error) : ICommandRunner
    {
        public Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct) =>
            Task.FromResult(CommandResult.StartFailure(error, spec));
    }

    private sealed class RefusingGate : ICommandGate
    {
        public ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct) =>
            ValueTask.FromResult(CommandGateDecision.Refuse(ProgramRules.PrivilegeRefusal));

        public ValueTask<CommandGateDecision> CheckShellAsync(Core.Permissions.Shell.ShellGateRequest request, CancellationToken ct) =>
            ValueTask.FromResult(CommandGateDecision.Refuse(ProgramRules.PrivilegeRefusal));
    }
}

using System.Text.Json;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Permissions.Shell;
using Kodemancer.Core.Tests.Tools.Files;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.PowerShell;

namespace Kodemancer.Core.Tests.Tools.Commands;

/// <summary>
/// Review F-02: the gate and the helper search the same PATH, and that PATH has no entry that depends on the current
/// location. With <c>PATH=.;&lt;bin&gt;</c> and a planted <c>git.ps1</c>/<c>git.cmd</c> in the working directory, the real
/// policy gate resolves <c>&lt;bin&gt;/git</c> and allows <c>git status</c> with no prompt, and the child's PATH (the same
/// object the gate saw) no longer holds <c>.</c>. Host OS rules (separator, native file name, execute bit).
/// </summary>
public sealed class RunCommandPathTests
{
    private static readonly bool Windows = OperatingSystem.IsWindows();

    private static readonly char Sep = Windows ? ';' : ':';

    [Fact]
    public async Task Execute_DotOnPath_GateAndChildSearchOnlyAbsoluteEntries_ReviewF02()
    {
        using var ws = new TempWorkspace();
        var bin = Path.Combine(ws.Parent, "bin");
        Directory.CreateDirectory(bin);
        var git = Path.Combine(bin, Windows ? "git.exe" : "git");
        File.WriteAllText(git, "x");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(git, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }
        // What a model could plant in the workspace to shadow git through a `.` entry.
        File.WriteAllText(ws.PathOf("git.ps1"), "x");
        File.WriteAllText(ws.PathOf("git.cmd"), "x");
        File.WriteAllText(ws.PathOf("git"), "x");
        var human = new DenyingHuman();
        var store = new InMemoryPolicyStore(new CommandPolicy(allowed: ["git status"], denied: []) { Mode = PermissionMode.Allowlist });
        var broker = new ApprovalBroker(_ => store, human);
        human.Broker = broker;
        var context = new ApprovalContext("p1", "run1", AgentRole.Developer, "T01", "exec1");
        var gate = new SeeingGate(new PolicyCommandGate(store, broker, human, () => context) { Windows = Windows, ShellParser = ShellParser.Instance });
        var runner = new RecordingRunner();
        var options = ShellKit.Options(new RunCommandOptions
        {
            TempRoot = ws.Parent,
            HostEnvironment = new Dictionary<string, string> { ["PATH"] = $".{Sep}rel{Sep}{bin}", ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD" },
        });
        var reg = new ToolRegistry([new RunCommandTool(runner, gate, options)]);

        var r = await reg.ExecuteAsync("run_command", JsonSerializer.Serialize(new { command = "git status" }), ws.Context, CancellationToken.None);

        Assert.False(r.IsError, r.Content);
        Assert.Empty(human.Prompts);
        Assert.Equal(1, runner.Calls);
        Assert.Same(gate.Seen!.Environment, runner.Last!.Environment);
        Assert.Equal(bin, CommandEnvironment.Get(runner.Last.Environment, "PATH", Windows));
    }

    private sealed class SeeingGate(ICommandGate inner) : ICommandGate
    {
        public ShellGateRequest? Seen { get; private set; }

        public ValueTask<CommandGateDecision> CheckAsync(CommandGateRequest request, CancellationToken ct) => inner.CheckAsync(request, ct);

        public ValueTask<CommandGateDecision> CheckShellAsync(ShellGateRequest request, CancellationToken ct)
        {
            Seen = request;
            return inner.CheckShellAsync(request, ct);
        }
    }

    private sealed class DenyingHuman : IPermissionEventSink
    {
        public ApprovalBroker? Broker { get; set; }

        public List<PendingApproval> Prompts { get; } = [];

        public void Publish(PermissionEvent permissionEvent)
        {
            if (permissionEvent is PermissionRequested r)
            {
                Prompts.Add(r.Request);
                Broker?.Resolve(r.Request.ProjectId, r.Request.RequestId, ApprovalDecision.Deny);
            }
        }
    }
}

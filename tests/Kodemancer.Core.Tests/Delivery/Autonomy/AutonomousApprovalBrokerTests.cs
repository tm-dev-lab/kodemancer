using Kodemancer.Core.Delivery.Autonomy;
using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Delivery.Autonomy;

/// <summary>
/// M3-24 (1)/(10): in Autonomous mode commands run in Full auto, and what Full auto would send to the human (the existing
/// dangerous classification, LTP-080..083, and the folder boundary, LTP-054/082) is denied alone, recorded, and the session goes on.
/// No new text list: the same gate, a broker that never waits.
/// </summary>
public sealed class AutonomousApprovalBrokerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private const string Root = "/abs/workspace";

    private readonly RecordingEventSink _events = new();

    private readonly List<AloneDecision> _taken = [];

    /// <param name="autonomous">The gate as the Autonomous executor session builds it (<see cref="PolicyCommandGate.RunOpaqueDoubts"/>).</param>
    private (PolicyCommandGate Gate, AutonomousApprovalBroker Broker) Build(bool autonomous = true)
    {
        var store = new InMemoryPolicyStore(new CommandPolicy(allowed: ["dotnet test*"], denied: ["curl *"]) { Mode = PermissionMode.FullAuto });
        var broker = new AutonomousApprovalBroker(() => Now, _taken.Add);
        var gate = new PolicyCommandGate(store, broker, _events, () => new ApprovalContext("p1", "run1", AgentRole.Developer, "T01", "exec1"))
        {
            Windows = false,
            RunOpaqueDoubts = autonomous,
        };
        return (gate, broker);
    }

    private static CommandGateRequest Req(string command)
    {
        var tokens = CommandTokenizer.Tokenize(command).Value;
        return new(new PreparedCommand(tokens, "/usr/bin/" + tokens[0], tokens.Skip(1).ToList(), false), ".", command, Root);
    }

    [Theory]
    [InlineData("npm publish")] // LTP-081 exclusion: publishing
    [InlineData("npm install -g left-pad")] // LTP-081 exclusion: global install
    [InlineData("git push")] // LTP-056 whitelist miss
    [InlineData("rm -rf .")] // LTP-082 doubt: covers the workspace root
    [InlineData("sh -c 'rm -rf .'")] // a shell, but on the root: LTP-082 keeps it out
    [InlineData("bash -c 'cat /etc/passwd'")] // a shell reaching outside the project
    [InlineData("sh -c 'cat .git/config'")] // a shell into a protected folder
    [InlineData("cat .git/config")] // LTP-082 protected folder
    public async Task CheckAsync_IrreversibleOrOutsideTheProject_DeniedAloneRecordedAndToldToGoAnotherWay_LTP081(string command)
    {
        var (gate, broker) = Build();

        var decision = await gate.CheckAsync(Req(command), CancellationToken.None);

        Assert.False(decision.Allowed);
        Assert.Contains("reach the goal another way", decision.Reason, StringComparison.Ordinal);
        var recorded = Assert.Single(broker.Decisions);
        Assert.Equal((DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand, Now), (recorded.Kind, recorded.Reason, recorded.At));
        Assert.Equal(command, recorded.Details[0]);
        Assert.Equal(recorded, Assert.Single(_taken)); // handed to the runner as it is denied (review F-02)
        Assert.Empty(_events.Events.OfType<PermissionRequested>()); // nothing waits for a person
        Assert.Empty(_events.Events.OfType<CommandAutoApproved>());
    }

    [Theory]
    [InlineData("sh -c make")] // a shell
    [InlineData("python tools/gen.py")] // an interpreter
    [InlineData("node scripts/build.js")]
    [InlineData("npx tsc")] // a package runner
    [InlineData("make all")] // a build tool
    [InlineData("sed -i s/a/b/ src/x.txt")]
    [InlineData("bash -c 'npm run build'")]
    [InlineData("echo $HOME")] // dynamic text
    public async Task CheckAsync_AutonomousOpaqueDoubt_RunsInsideTheAppsLimitsAnnouncedNotDecided_F04(string command)
    {
        var (gate, broker) = Build();

        var decision = await gate.CheckAsync(Req(command), CancellationToken.None);

        Assert.True(decision.Allowed, decision.Reason);
        Assert.Empty(broker.Decisions);
        var announced = Assert.Single(_events.Events.OfType<CommandAutoApproved>()); // LTP-085: said, never silent
        Assert.Contains("Autonomous mode", announced.JudgeReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("sh -c make")]
    [InlineData("python tools/gen.py")]
    [InlineData("echo $HOME")]
    public async Task CheckAsync_FullAutoOutsideAutonomous_OpaqueDoubtStillAsks_LTP083(string command)
    {
        var (gate, broker) = Build(autonomous: false);

        Assert.False((await gate.CheckAsync(Req(command), CancellationToken.None)).Allowed);
        Assert.Single(broker.Decisions); // the broker was asked, as Full auto always did without a judge
        Assert.Empty(_events.Events.OfType<CommandAutoApproved>());
    }

    [Theory]
    [InlineData("sh -c make", true)]
    [InlineData("python tools/gen.py", true)]
    [InlineData("echo $HOME", true)]
    [InlineData("bash -c 'cat /etc/passwd'", false)]
    [InlineData("sh -c 'rm -rf ..'", false)]
    [InlineData("python /opt/x.py", false)]
    [InlineData("rm -rf ..", false)]
    public void Classify_OpaqueOnlyWithoutRootOrOutsideFacts_F04(string command, bool opaqueOnly)
    {
        var tokens = CommandTokenizer.Tokenize(command).Value;

        var danger = DangerClassifier.Classify(tokens, false, new CommandLocation(Root, ".", false));

        Assert.Equal(DangerKind.Doubt, danger.Kind);
        Assert.Equal(opaqueOnly, danger.OpaqueOnly);
    }

    [Theory]
    [InlineData("bash -c 'rm -rf $HOME'")]
    [InlineData("sh -c 'cd ~ && rm -rf *'")]
    [InlineData("sh -c 'cd && rm -rf *'")]
    [InlineData("bash -c 'rm -rf \"$(dirname \"$PWD\")\"'")]
    [InlineData("cmd /c \"rd /s /q %USERPROFILE%\"")]
    [InlineData("pwsh -c 'Remove-Item -Recurse -Force $env:USERPROFILE'")]
    [InlineData("sh -c 'cd - && make'")] // the previous folder
    [InlineData("sh -c 'cd .. && make'")] // above the project
    [InlineData("sh -c 'popd && rm -rf *'")]
    [InlineData("sh -c 'pushd && rm -rf *'")]
    [InlineData("pwsh -c 'Set-Location -Path ~; Remove-Item -Recurse *'")]
    [InlineData("cmd /c \"cd.. && rd /s /q x\"")] // cmd's glued form
    [InlineData("cmd /c \"rd /s /q !USERPROFILE!\"")] // delayed expansion
    [InlineData("sh -c 'if true; then cd; fi; rm -rf *'")] // a keyword before the folder change
    [InlineData("find src -exec sh -c 'cd ~ && rm -rf *' ';'")] // code left in one token
    [InlineData("sh -c 'make \"unterminated'")] // wrapped code that cannot be read
    [InlineData("python -c \"import shutil, os; shutil.rmtree(os.path.expanduser('x'))\"")]
    [InlineData("node -e \"require('fs').rmSync(require('os').homedir(), {recursive: true})\"")]
    [InlineData("ruby -e 'FileUtils.rm_rf(Dir.home)'")]
    [InlineData("perl -e 'unlink \"/etc/x\"'")]
    [InlineData("python -c \"open('../x', 'w')\"")]
    [InlineData("npm exec -- bash -c 'rm -rf $HOME'")] // a shell behind a launcher the expansion does not walk
    [InlineData("pnpm exec sh -c 'cd && rm -rf *'")]
    [InlineData("npm exec -- sh -c 'cd ~ && rm -rf *'")]
    [InlineData("sh -c 'pushd +1 && rm -rf *'")]
    public async Task CheckAsync_AutonomousComputedTarget_DeniedAloneAndRecorded_F07(string command)
    {
        var (gate, broker) = Build();

        var decision = await gate.CheckAsync(Req(command), CancellationToken.None);

        Assert.False(decision.Allowed);
        Assert.Contains("reach the goal another way", decision.Reason, StringComparison.Ordinal);
        var recorded = Assert.Single(broker.Decisions);
        Assert.Equal((DecisionKind.CommandDenied, AutonomyCodes.DangerousCommand), (recorded.Kind, recorded.Reason));
        Assert.Equal(command, recorded.Details[0]);
        Assert.Empty(_events.Events.OfType<CommandAutoApproved>());
    }

    /// <summary>F-07: a bare <c>~</c> argument is already a hard denial of the evaluator (LTP-069), before any mode: never run.</summary>
    [Theory]
    [InlineData("wsl rm -rf ~")]
    [InlineData("make -C ~/x")]
    public async Task CheckAsync_HomeFolderArgument_DeniedByPolicyBeforeAnyMode_LTP069(string command)
    {
        var (gate, broker) = Build();

        var decision = await gate.CheckAsync(Req(command), CancellationToken.None);

        Assert.False(decision.Allowed);
        Assert.True(decision.IsDenial);
        Assert.Contains("home directory (LTP-069)", decision.Reason, StringComparison.Ordinal);
        Assert.Empty(broker.Decisions); // a policy denial, as for denied patterns: not a decision taken alone
        Assert.Empty(_events.Events.OfType<CommandAutoApproved>());
    }

    [Theory]
    [InlineData("sh -c 'cd src && make'")] // a literal folder inside the project
    [InlineData("pwsh -c 'Set-Location -Path src; npm run build'")]
    [InlineData("python -c \"print(1)\"")]
    [InlineData("git log HEAD~1")] // ~ inside a word is not the home folder
    [InlineData("npm exec -- sh -c make")] // a launched shell with literal targets is as before
    public async Task CheckAsync_AutonomousLiteralTargets_StillRun_F07(string command)
    {
        var (gate, broker) = Build();

        Assert.True((await gate.CheckAsync(Req(command), CancellationToken.None)).Allowed);
        Assert.Empty(broker.Decisions);
    }

    [Theory]
    [InlineData("bash -c 'rm -rf $HOME'", false)]
    [InlineData("bash -c 'rm -rf $HOME'", true)]
    [InlineData("cmd /c \"rd /s /q %USERPROFILE%\"", false)]
    [InlineData("cmd /c \"rd /s /q %USERPROFILE%\"", true)]
    [InlineData("pwsh -c 'Remove-Item -Recurse -Force $env:USERPROFILE'", false)]
    [InlineData("pwsh -c 'Remove-Item -Recurse -Force $env:USERPROFILE'", true)]
    [InlineData("wsl rm -rf ~", false)]
    [InlineData("wsl rm -rf ~", true)]
    public void Classify_ComputedTargetUnderAWrapper_IsNotOpaqueOnly_F07(string command, bool windows)
    {
        var tokens = CommandTokenizer.Tokenize(command).Value;

        var danger = DangerClassifier.Classify(tokens, false, new CommandLocation(windows ? @"C:\ws" : Root, ".", windows));

        Assert.NotEqual(DangerKind.None, danger.Kind);
        Assert.False(danger.OpaqueOnly);
    }

    /// <summary>F-07: each <c>cd ..</c> walks up from the last folder, so from a deep working directory four of them leave the project.</summary>
    [Theory]
    [InlineData("sh -c 'cd .. && cd .. && cd .. && cd .. && rm -rf *'")]
    [InlineData("sh -c 'cd src/../.. && rm -rf *'")]
    public async Task CheckAsync_AutonomousRelativeClimbFromADeepFolder_DeniedAloneAndRecorded_F07(string command)
    {
        var (gate, broker) = Build();
        var tokens = CommandTokenizer.Tokenize(command).Value;
        var request = new CommandGateRequest(new PreparedCommand(tokens, "/usr/bin/sh", tokens.Skip(1).ToList(), false), "a/b/c", command, Root);

        Assert.False(DangerClassifier.Classify(tokens, false, new CommandLocation(Root, "a/b/c", false)).OpaqueOnly);
        Assert.False((await gate.CheckAsync(request, CancellationToken.None)).Allowed);
        Assert.Equal(DecisionKind.CommandDenied, Assert.Single(broker.Decisions).Kind);
    }

    [Theory]
    [InlineData("bash -c 'rm -rf $HOME'")]
    [InlineData("sh -c 'cd && rm -rf *'")]
    [InlineData("cmd /c \"rd /s /q %USERPROFILE%\"")]
    public async Task CheckAsync_FullAutoOutsideAutonomous_ComputedTargetStillAsksAsBefore_F07(string command)
    {
        var (gate, broker) = Build(autonomous: false);

        Assert.False((await gate.CheckAsync(Req(command), CancellationToken.None)).Allowed);
        Assert.Single(broker.Decisions); // the broker was asked, as Full auto always did without a judge
        Assert.Empty(_events.Events.OfType<CommandAutoApproved>());
    }

    [Fact]
    public async Task CheckAsync_OrdinaryCommandInFullAuto_RunsWithNothingDecided_LTP085()
    {
        var (gate, broker) = Build();

        Assert.True((await gate.CheckAsync(Req("npm run build"), CancellationToken.None)).Allowed);
        Assert.Empty(broker.Decisions);
        Assert.Single(_events.Events.OfType<CommandAutoApproved>());
    }

    [Fact]
    public async Task CheckAsync_DeniedPattern_StaysAPolicyDenialNotADecision_LTP080()
    {
        var (gate, broker) = Build();

        Assert.False((await gate.CheckAsync(Req("curl x"), CancellationToken.None)).Allowed);
        Assert.Empty(broker.Decisions);
    }

    [Fact]
    public async Task CheckWriteAsync_ProtectedWrite_DeniedAloneAndRecorded_M1_20()
    {
        var (gate, broker) = Build();

        var decision = await gate.CheckWriteAsync(new WriteGateRequest("write_file", ".git/hooks/pre-commit", "protected path"), CancellationToken.None);

        Assert.False(decision.Allowed);
        Assert.Equal(DecisionKind.CommandDenied, Assert.Single(broker.Decisions).Kind);
    }

    [Fact]
    public async Task RequestAsync_SecretInTheCommand_RedactedInTheRecord_DLV048()
    {
        var broker = new AutonomousApprovalBroker(() => Now);
        var key = "sk-" + "abcdefghijklmnop1234";

        await broker.RequestAsync(new ApprovalRequest(new ApprovalContext("p1", "r", AgentRole.Developer, "T01", "e"), "deploy --key=" + key, false),
            CancellationToken.None);

        Assert.DoesNotContain(key, Assert.Single(broker.Decisions).Details[0], StringComparison.Ordinal);
    }
}

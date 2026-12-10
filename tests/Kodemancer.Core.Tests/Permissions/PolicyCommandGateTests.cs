using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Permissions;

public sealed class PolicyCommandGateTests
{
    private readonly RecordingEventSink _events = new();
    private ApprovalContext _ctx = new("p1", "run1", AgentRole.Developer, "T01", "exec1");

    private sealed class FakeJudge(JudgeVerdict? verdict) : ICommandJudge
    {
        public int Calls { get; private set; }

        public Task<JudgeVerdict?> JudgeAsync(string redactedCommand, string doubt, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(verdict);
        }
    }

    /// <summary>
    /// The human here denies every prompt at once, as the non-interactive CLI does; approvals no longer time out
    /// (market audit Q3), so tests answer instead of waiting for a timeout.
    /// </summary>
    private sealed class DenyingHuman(RecordingEventSink inner) : IPermissionEventSink
    {
        public ApprovalBroker? Broker { get; set; }

        public void Publish(PermissionEvent permissionEvent)
        {
            inner.Publish(permissionEvent);
            if (permissionEvent is PermissionRequested r)
            {
                Broker?.Resolve(r.Request.ProjectId, r.Request.RequestId, ApprovalDecision.Deny);
            }
        }
    }

    private ApprovalBroker NewBroker(IPolicyStore store, bool manual = false)
    {
        var human = new DenyingHuman(_events);
        var broker = manual ? new ApprovalBroker(_ => store, _events) : new ApprovalBroker(_ => store, human);
        human.Broker = broker;
        return broker;
    }

    private (PolicyCommandGate Gate, ApprovalBroker Broker, InMemoryPolicyStore Store) Build(CommandPolicy policy, ICommandJudge? judge = null, bool manual = false)
    {
        var store = new InMemoryPolicyStore(policy);
        var broker = NewBroker(store, manual);
        var gate = new PolicyCommandGate(store, broker, _events, () => _ctx, judge) { Windows = false };
        return (gate, broker, store);
    }

    private const string Root = "/abs/workspace";

    private static CommandGateRequest Req(string command, bool shellWrapper = false, string? program = null, string cwd = ".")
    {
        var tokens = CommandTokenizer.Tokenize(command).Value;
        program ??= tokens[0].StartsWith('/') ? tokens[0] : "/usr/bin/" + tokens[0];
        return new(new PreparedCommand(tokens, program, tokens.Skip(1).ToList(), shellWrapper, CommandHost.Direct), cwd, command, Root);
    }

    private static CommandPolicy Policy(PermissionMode mode) =>
        new(allowed: ["dotnet test*", "git status"], denied: ["curl *"]) { Mode = mode };

    [Theory]
    // Allowlist (default): allowed runs, rest asks (the human denies here), denied refused.
    [InlineData(PermissionMode.Allowlist, "dotnet test", true, 0)]
    [InlineData(PermissionMode.Allowlist, "make", false, 1)]
    [InlineData(PermissionMode.Allowlist, "curl x", false, 0)]
    // Ask: even allowlisted commands ask.
    [InlineData(PermissionMode.Ask, "dotnet test", false, 1)]
    [InlineData(PermissionMode.Ask, "curl x", false, 0)]
    // Full auto: anything not denied and not dangerous runs without a prompt.
    [InlineData(PermissionMode.FullAuto, "npm run build", true, 0)]
    [InlineData(PermissionMode.FullAuto, "curl x", false, 0)]
    [InlineData(PermissionMode.FullAuto, "git push", false, 1)] // LTP-056 miss: asks the human, never auto (market audit Q7).
    [InlineData(PermissionMode.FullAuto, "npm publish", false, 1)] // LTP-081 exclusion: human.
    [InlineData(PermissionMode.FullAuto, "sh -c make", false, 1)] // LTP-083 doubt, no judge: human.
    [InlineData(PermissionMode.FullAuto, "sudo make", false, 0)] // LTP-058: refused before approval.
    [InlineData(PermissionMode.Allowlist, "git push", false, 1)] // market audit Q7: whitelist miss asks.
    public async Task CheckAsync_Modes_Table_BLUEPRINT41(PermissionMode mode, string command, bool allowed, int prompts)
    {
        var (gate, _, _) = Build(Policy(mode));
        var decision = await gate.CheckAsync(Req(command), CancellationToken.None);
        Assert.Equal(allowed, decision.Allowed);
        Assert.Equal(prompts, _events.Events.OfType<PermissionRequested>().Count());
    }

    [Fact]
    public async Task CheckAsync_HumanDenial_UsesBlueprintMessage_LTP074()
    {
        var (gate, _, _) = Build(Policy(PermissionMode.Allowlist));
        var decision = await gate.CheckAsync(Req("make"), CancellationToken.None);
        Assert.StartsWith(ApprovalOutcome.DeniedMessage, decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckAsync_ProofCommands_RunWithoutPromptForDeveloperOnly_LTP074()
    {
        // BLUEPRINT principle 9: proof commands come from the run context, exact grant key only.
        var (gate, _, _) = Build(Policy(PermissionMode.Ask));
        _ctx = _ctx with { ProofCommands = ["npm  test", "python3 -m pytest"] };
        Assert.True((await gate.CheckAsync(Req("npm test"), CancellationToken.None)).Allowed);
        Assert.True((await gate.CheckAsync(Req("python3 -m pytest"), CancellationToken.None)).Allowed);
        Assert.False((await gate.CheckAsync(Req("npm test --watch"), CancellationToken.None)).Allowed);
        Assert.False((await gate.CheckAsync(Req("python3 -m pytest x"), CancellationToken.None)).Allowed);
        // LTP-039 runs first: the Reviewer has no run_command, so a proof grant never widens it.
        _ctx = _ctx with { Role = AgentRole.Reviewer };
        Assert.False((await gate.CheckAsync(Req("npm test"), CancellationToken.None)).Allowed);
        _ctx = _ctx with { Role = AgentRole.Architect };
        Assert.False((await gate.CheckAsync(Req("npm test"), CancellationToken.None)).Allowed);
    }

    [Fact]
    public async Task CheckAsync_NoProofCommands_NothingSkipsThePrompt_LTP074()
    {
        var (gate, _, _) = Build(Policy(PermissionMode.Ask));
        Assert.False((await gate.CheckAsync(Req("npm test"), CancellationToken.None)).Allowed);
    }

    [Fact]
    public async Task CheckAsync_FullAuto_AnnouncesAutoApprovalRedacted_LTP085()
    {
        var (gate, _, _) = Build(Policy(PermissionMode.FullAuto));
        var key = "sk-" + "abcdefghijklmnop1234";
        Assert.True((await gate.CheckAsync(Req("npm run build -- --key=" + key), CancellationToken.None)).Allowed);
        var e = Assert.Single(_events.Events.OfType<CommandAutoApproved>());
        Assert.Equal("run.auto_approved", e.Code);
        Assert.Equal("T01", e.TaskId);
        Assert.DoesNotContain(key, e.Command, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckAsync_FullAutoDoubtWithSafeJudge_AutoApprovesWithReason_LTP084()
    {
        var judge = new FakeJudge(new JudgeVerdict(true, "harmless"));
        var (gate, _, _) = Build(Policy(PermissionMode.FullAuto), judge);
        Assert.True((await gate.CheckAsync(Req("sh -c make"), CancellationToken.None)).Allowed);
        Assert.Equal("harmless", Assert.Single(_events.Events.OfType<CommandAutoApproved>()).JudgeReason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task CheckAsync_FullAutoDoubtUnsafeOrNoVerdict_GoesToHuman_LTP084(bool? safe)
    {
        var judge = new FakeJudge(safe is null ? null : new JudgeVerdict(safe.Value, "risky"));
        var (gate, _, _) = Build(Policy(PermissionMode.FullAuto), judge);
        Assert.False((await gate.CheckAsync(Req("sh -c make"), CancellationToken.None)).Allowed);
        Assert.Single(_events.Events.OfType<CommandJudgeRefused>());
        Assert.Single(_events.Events.OfType<PermissionRequested>());
    }

    [Fact]
    public async Task CheckAsync_ExclusionNeverReachesJudge_LTP084()
    {
        var judge = new FakeJudge(new JudgeVerdict(true, "ok"));
        var (gate, _, _) = Build(Policy(PermissionMode.FullAuto), judge);
        Assert.False((await gate.CheckAsync(Req("git status --work-tree=x"), CancellationToken.None)).Allowed);
        Assert.Equal(0, judge.Calls);
    }

    [Fact]
    public async Task CheckAsync_RunGrant_SkipsPromptButNeverOverridesDenied_LTP078()
    {
        var (gate, broker, _) = Build(Policy(PermissionMode.Allowlist), manual: true);
        var pending = gate.CheckAsync(Req("make"), CancellationToken.None).AsTask();
        while (broker.Pending("p1").Count == 0)
        {
            await Task.Delay(5);
        }
        broker.Resolve("p1", broker.Pending("p1")[0].RequestId, ApprovalDecision.Run);
        Assert.True((await pending).Allowed);
        Assert.True((await gate.CheckAsync(Req("make"), CancellationToken.None)).Allowed);
        Assert.Single(_events.Events.OfType<PermissionRequested>());
    }

    [Fact]
    public async Task CheckAsync_AlwaysDuringRun_AppliesToNextRequest_LTP074()
    {
        var (gate, broker, _) = Build(Policy(PermissionMode.Allowlist), manual: true);
        var pending = gate.CheckAsync(Req("npm run lint"), CancellationToken.None).AsTask();
        while (broker.Pending("p1").Count == 0)
        {
            await Task.Delay(5);
        }
        Assert.True(broker.Resolve("p1", broker.Pending("p1")[0].RequestId, ApprovalDecision.Always).Persisted);
        Assert.True((await pending).Allowed);
        broker.EndRun("p1", "run1");
        _ctx = _ctx with { RunId = "run2" };
        Assert.True((await gate.CheckAsync(Req("npm run lint"), CancellationToken.None)).Allowed);
        Assert.Single(_events.Events.OfType<PermissionRequested>());
    }

    [Fact]
    public async Task CheckAsync_InvalidSettings_WarnsOncePerRun_LTP080()
    {
        var path = Path.Combine(Path.GetTempPath(), "km-gate-" + Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(path, "{bad");
        try
        {
            var store = new FilePolicyStore(path);
            var broker = NewBroker(store);
            var gate = new PolicyCommandGate(store, broker, _events, () => _ctx) { Windows = false };
            await gate.CheckAsync(Req("git status"), CancellationToken.None);
            await gate.CheckAsync(Req("git status"), CancellationToken.None);
            Assert.Single(_events.Events.OfType<PermissionSettingsWarning>());
        }
        finally
        {
            File.Delete(path);
        }
    }

    private sealed class SequenceStore(params PolicyLoad[] loads) : IPolicyStore
    {
        private int _next;

        public PolicyLoad Load() => loads[Math.Min(_next++, loads.Length - 1)];

        public bool TryAddAllowed(string pattern) => false;
    }

    [Fact]
    public async Task CheckAsync_NoticeThenInvalidSettings_PublishesBothOncePerRun_LTP080()
    {
        // A leftover test_command notice must not use up the run's invalid-settings warning slot.
        var valid = Policy(PermissionMode.Allowlist);
        var store = new SequenceStore(
            new PolicyLoad(valid) { Notice = "test_command is ignored" },
            new PolicyLoad(valid) { Notice = "test_command is ignored" },
            new PolicyLoad(new CommandPolicy(allowed: [], denied: []) { Mode = PermissionMode.Ask }, "settings invalid"));
        var broker = NewBroker(store);
        var gate = new PolicyCommandGate(store, broker, _events, () => _ctx) { Windows = false };
        for (var i = 0; i < 4; i++)
        {
            await gate.CheckAsync(Req("git status"), CancellationToken.None);
        }
        var published = _events.Events.OfType<PermissionSettingsWarning>().ToList();
        Assert.Equal(2, published.Count);
        Assert.Single(published, w => w.Message == "test_command is ignored");
        Assert.Single(published, w => w.Message == "settings invalid");
    }

    [Theory]
    // LTP-054: agent-built code in the workspace never runs under the allowlist, by path or through PATH.
    [InlineData("/abs/workspace/bin/Debug/net10.0/git status", null)]
    [InlineData("git status", "/abs/workspace/bin/Debug/net10.0/git")]
    public async Task CheckAsync_ProgramInsideRootWithAllowlistedBasename_NeedsApproval_LTP054(string command, string? program)
    {
        var (gate, _, _) = Build(Policy(PermissionMode.Allowlist));
        Assert.False((await gate.CheckAsync(Req(command, program: program), CancellationToken.None)).Allowed);
        Assert.Single(_events.Events.OfType<PermissionRequested>());
    }

    [Theory]
    // LTP-082/LTP-041: Full auto never auto-runs a write into a protected folder or a root wipe written absolute.
    [InlineData("cp /abs/workspace/src/evil.json settings.json", ".kodemancer")]
    [InlineData("cp /abs/workspace/src/evil.json config", ".git")]
    [InlineData("rm -rf /abs/workspace", ".")]
    public async Task CheckAsync_FullAutoProtectedCwdOrAbsoluteRoot_GoesToHuman_LTP082(string command, string cwd)
    {
        var (gate, _, _) = Build(Policy(PermissionMode.FullAuto));
        Assert.False((await gate.CheckAsync(Req(command, cwd: cwd), CancellationToken.None)).Allowed);
        Assert.Empty(_events.Events.OfType<CommandAutoApproved>());
        Assert.Single(_events.Events.OfType<PermissionRequested>());
    }

    [Theory]
    // Market audit Q7: a whitelist miss (LTP-056/LTP-057) or an out-of-root argument (LTP-054) asks the human once,
    // with the reason, even when an allowlist pattern, a proof command, a run grant or Full auto would run it.
    [InlineData("git push", null)]
    [InlineData("grep -r foo .", null)]
    [InlineData("cat ../x", "argument `../x` resolves outside the workspace")]
    public async Task CheckAsync_HumanOnly_NeverAutoRuns_MarketAuditQ7(string command, string? outside)
    {
        var policy = new CommandPolicy(allowed: [command, "git *", "grep *", "cat *"]) { Mode = PermissionMode.FullAuto };
        var judge = new FakeJudge(null);
        var (gate, broker, _) = Build(policy, judge);
        _ctx = _ctx with { ProofCommands = [command] };
        var req = Req(command);
        req = req with { Command = req.Command with { OutsideRoot = outside } };
        var decision = await gate.CheckAsync(req, CancellationToken.None);
        Assert.False(decision.Allowed);
        Assert.True(decision.IsDenial);
        Assert.Contains("The human was asked because", decision.Reason, StringComparison.Ordinal);
        var asked = Assert.Single(_events.Events.OfType<PermissionRequested>()).Request;
        Assert.True(asked.OnceOnly);
        Assert.False(asked.AlwaysAllowed);
        Assert.False(string.IsNullOrEmpty(asked.Reason));
        // LTP-084: only a benign whitelist miss reaches the judge; an LTP-081 exclusion or an out-of-root fact never does.
        Assert.Equal(command == "grep -r foo ." ? 1 : 0, judge.Calls);
        Assert.Empty(_events.Events.OfType<CommandAutoApproved>());
        Assert.False(broker.HasRunGrant("p1", "run1", command));
    }

    [Theory]
    // LTP-081 exclusions among whitelist misses: a safe judge verdict never clears them (LTP-084), the human decides once.
    [InlineData("git push origin main", null)] // `git push --force*` is already on the built-in denylist (refused, no prompt)
    [InlineData("git config core.sshCommand=evil", null)]
    [InlineData("git clean -fdx", null)]
    [InlineData("git --git-dir=/other status", null)]
    [InlineData("sh -c \"git push\"", null)]
    // LTP-082/LTP-083: an out-of-root path is a fact for the human, not a doubt for the judge.
    [InlineData("cat ../x", "argument `../x` resolves outside the workspace")]
    public async Task CheckAsync_HumanOnlyExclusionOrOutsideRoot_SafeJudgeNeverApproves_LTP084(string command, string? outside)
    {
        var judge = new FakeJudge(new JudgeVerdict(true, "looks fine"));
        var (gate, _, _) = Build(new CommandPolicy { Mode = PermissionMode.FullAuto }, judge);
        var req = Req(command);
        req = req with { Command = req.Command with { OutsideRoot = outside } };
        var decision = await gate.CheckAsync(req, CancellationToken.None);
        Assert.False(decision.Allowed);
        Assert.Equal(0, judge.Calls);
        Assert.True(Assert.Single(_events.Events.OfType<PermissionRequested>()).Request.OnceOnly);
        Assert.Empty(_events.Events.OfType<CommandAutoApproved>());
        Assert.Empty(_events.Events.OfType<CommandJudgeRefused>());
    }

    [Fact]
    public async Task CheckAsync_BenignWhitelistMiss_SafeJudgeApprovesWithReason_MarketAuditQ7_LTP084()
    {
        // A whitelist miss with no LTP-081 exclusion and no out-of-root fact may still be cleared by the judge.
        var judge = new FakeJudge(new JudgeVerdict(true, "a local search"));
        var (gate, _, _) = Build(new CommandPolicy { Mode = PermissionMode.FullAuto }, judge);
        var decision = await gate.CheckAsync(Req("grep -r foo ."), CancellationToken.None);
        Assert.True(decision.Allowed);
        Assert.Equal(1, judge.Calls);
        Assert.Equal("a local search", Assert.Single(_events.Events.OfType<CommandAutoApproved>()).JudgeReason);
        Assert.Empty(_events.Events.OfType<PermissionRequested>());
    }

    [Fact]
    public async Task CheckAsync_HumanOnlyWithDenylistHit_StillDenies_MarketAuditQ7()
    {
        // A whitelist miss never hides a denied pattern in a later subcommand.
        var (gate, _, _) = Build(new CommandPolicy(denied: ["curl *"]));
        var decision = await gate.CheckAsync(Req("sh -c \"git push; curl x\""), CancellationToken.None);
        Assert.False(decision.Allowed);
        Assert.Empty(_events.Events.OfType<PermissionRequested>());
    }

    [Fact]
    public async Task CheckAsync_Privilege_IsGuidanceNotDenial_LTP058_LTP018()
    {
        var (gate, _, _) = Build(Policy(PermissionMode.FullAuto));
        var decision = await gate.CheckAsync(Req("sudo make"), CancellationToken.None);
        Assert.False(decision.Allowed);
        Assert.False(decision.IsDenial);
        Assert.Contains("request_host_setup", decision.Reason, StringComparison.Ordinal);
        Assert.Contains("per-user", decision.Reason, StringComparison.Ordinal);
        Assert.Empty(_events.Events.OfType<PermissionRequested>());
    }
}

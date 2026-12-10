using Kodemancer.Core.Permissions;
using Kodemancer.Core.Permissions.Shell;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.PowerShell.Tests;

/// <summary>
/// A real <see cref="PolicyCommandGate"/> with the real parser over a throwaway workspace under TMPDIR (set per run by
/// scripts/test.sh). The human answers every prompt at once with <see cref="Answer"/>. Native programs resolve in a fake
/// PATH: every name exists under <c>/usr/bin</c> (or <c>C:\bin</c> with Windows rules).
/// </summary>
internal sealed class ShellGateFixture : IDisposable
{
    private readonly string _parent;

    public ShellGateFixture(
        CommandPolicy policy, bool windows = false, ICommandJudge? judge = null, Func<string, bool>? isExecutable = null, Func<string, bool>? fileExists = null,
        bool runOpaqueDoubts = false)
    {
        FileExists = fileExists ?? (_ => false);
        _parent = Path.Combine(Path.GetTempPath(), "km-shell-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(_parent, "ws");
        foreach (var dir in new[] { "src", ".git", ".github/workflows", ".vscode" })
        {
            Directory.CreateDirectory(Path.Combine(root, dir));
        }
        File.WriteAllText(Path.Combine(root, "src", "a.txt"), "a");
        File.WriteAllText(Path.Combine(_parent, "secret.txt"), "secret");
        Root = new PathSandbox(root).Root;
        Windows = windows;
        Store = new InMemoryPolicyStore(policy);
        var human = new Human(Events, this);
        Broker = new ApprovalBroker(_ => Store, human);
        Gate = new PolicyCommandGate(Store, Broker, Events, () => Context, judge) { Windows = windows, ShellParser = ShellParser.Instance, RunOpaqueDoubts = runOpaqueDoubts };
        IsExecutable = isExecutable ?? (windows
            ? p => p.StartsWith(@"C:\bin\", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            : p => p.StartsWith("/usr/bin/", StringComparison.Ordinal));
    }

    public string Root { get; }

    public bool Windows { get; }

    public RecordingEventSink Events { get; } = new();

    public InMemoryPolicyStore Store { get; }

    public ApprovalBroker Broker { get; }

    public PolicyCommandGate Gate { get; }

    public Func<string, bool> IsExecutable { get; }

    /// <summary>Which <c>&lt;name&gt;.ps1</c> files exist on the fake PATH (none by default).</summary>
    public Func<string, bool> FileExists { get; }

    public ApprovalContext Context { get; set; } = new("p1", "run1", AgentRole.Developer, "T01", "exec1");

    /// <summary>The PATH the gate sees; defaults to the single fake bin directory.</summary>
    public string? PathVariable { get; set; }

    /// <summary>What the human answers.</summary>
    public ApprovalDecision Answer { get; set; } = ApprovalDecision.Deny;

    public IReadOnlyList<PendingApproval> Prompts => Events.Events.OfType<PermissionRequested>().Select(r => r.Request).ToList();

    public Task<CommandGateDecision> Check(string text, string cwd = ".") =>
        Gate.CheckShellAsync(
            new ShellGateRequest(text, cwd, Root, new Dictionary<string, string> { ["PATH"] = PathVariable ?? (Windows ? @"C:\bin" : "/usr/bin") })
            {
                IsExecutable = IsExecutable,
                FileExists = FileExists,
            },
            CancellationToken.None).AsTask();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_parent, recursive: true);
        }
        catch (IOException)
        {
            // scripts/test.sh removes the whole run folder anyway.
        }
    }

    private sealed class Human(RecordingEventSink inner, ShellGateFixture owner) : IPermissionEventSink
    {
        public void Publish(PermissionEvent permissionEvent)
        {
            inner.Publish(permissionEvent);
            if (permissionEvent is PermissionRequested r)
            {
                owner.Broker.Resolve(r.Request.ProjectId, r.Request.RequestId, owner.Answer);
            }
        }
    }
}

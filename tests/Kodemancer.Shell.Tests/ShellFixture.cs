using System.Text.Json;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Commands.Helper;
using Kodemancer.Core.Tools.Commands.Windows;
using Kodemancer.PowerShell;
using Xunit.Abstractions;

namespace Kodemancer.Shell.Tests;

/// <summary>
/// A throwaway workspace under TMPDIR (set per run by scripts/test.sh) and run_command wired to the real Job Object
/// runner and the real helper in <c>shell\</c> next to the tests. The gate allows every line that parses (the gate's
/// rules are tested in Kodemancer.PowerShell.Tests); the helper still re-checks the plan hash.
/// </summary>
internal sealed class ShellFixture : IDisposable
{
    public ShellFixture()
    {
        Parent = Path.Combine(Path.GetTempPath(), "km-shell-" + Guid.NewGuid().ToString("N"));
        Root = Path.Combine(Parent, "ws");
        Directory.CreateDirectory(Root);
        Context = ToolContext.ForWorkspace(Root);
    }

    public string Parent { get; }

    public string Root { get; }

    public ToolContext Context { get; }

    public static string HelperPath => ShellHelperLocator.DefaultPath(AppContext.BaseDirectory);

    /// <summary>True (and a note) when the helper cannot run here: off Windows (Decision Log: Windows only).</summary>
    public static bool Skip(ITestOutputHelper output)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.True(File.Exists(HelperPath), $"the build must place the helper at {HelperPath} (ShellHelper.targets)");
            return false;
        }
        output.WriteLine("skipped: the shell helper is Windows-only");
        return true;
    }

    public string PathOf(string rel) => Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));

    public Task<ToolOutput> Run(string command, RunCommandOptions? options = null, ICommandGate? gate = null, int? timeoutS = null)
    {
        var tool = new RunCommandTool(new WindowsCommandRunner(), gate ?? new AllowAllCommandGate(ShellParser.Instance), options ?? new RunCommandOptions
        {
            DefaultTimeout = TimeSpan.FromSeconds(120),
            MaxTimeout = TimeSpan.FromSeconds(120),
        });
        var args = timeoutS is { } t ? JsonSerializer.Serialize(new { command, timeout_s = t }) : JsonSerializer.Serialize(new { command });
        return new ToolRegistry([tool]).ExecuteAsync("run_command", args, Context, CancellationToken.None);
    }

    /// <summary>
    /// The real <see cref="PolicyCommandGate"/> in Allowlist mode, allowing <paramref name="allowed"/>; the human
    /// denies every prompt and each prompt is kept in <paramref name="prompts"/>.
    /// </summary>
    public static PolicyCommandGate DenyingPolicyGate(string[] allowed, out List<PendingApproval> prompts)
    {
        var store = new InMemoryPolicyStore(new CommandPolicy(allowed: allowed, denied: []) { Mode = PermissionMode.Allowlist });
        var human = new DenyingHuman();
        var broker = new ApprovalBroker(_ => store, human);
        human.Broker = broker;
        prompts = human.Prompts;
        var context = new ApprovalContext("p1", "run1", AgentRole.Developer, "T01", "exec1");
        return new PolicyCommandGate(store, broker, human, () => context) { Windows = true, ShellParser = ShellParser.Instance };
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Parent, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A killed process may hold a file for a moment; scripts/test.sh removes TMPDIR at the end anyway.
            Console.Error.WriteLine($"km-shell fixture: could not remove {Parent}: {ex.Message}");
        }
    }
}

internal sealed class DenyingHuman : IPermissionEventSink
{
    public ApprovalBroker? Broker { get; set; }

    public List<PendingApproval> Prompts { get; } = [];

    public void Publish(PermissionEvent permissionEvent)
    {
        if (permissionEvent is PermissionRequested r)
        {
            lock (Prompts)
            {
                Prompts.Add(r.Request);
            }
            Broker?.Resolve(r.Request.ProjectId, r.Request.RequestId, ApprovalDecision.Deny);
        }
    }
}

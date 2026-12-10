using System.Security.Cryptography;
using System.Text;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Agents.Spill;
using Kodemancer.Core.Models;
using Kodemancer.Core.Permissions;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Commands;
using Kodemancer.Core.Tools.Files;
using Kodemancer.PowerShell;

namespace Kodemancer.Cli;

/// <summary><c>kodemancer run</c>: the Developer loop in a repository with the real tools, gate and model.</summary>
public static class RunCommand
{
    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var repo = Path.GetFullPath(cli.Repo!, host.CurrentDirectory);
        if (!Directory.Exists(repo))
        {
            host.Err.WriteLine($"error: the repository folder {repo} does not exist");
            return ExitCodes.Usage;
        }
        var loaded = ConfigFile.Load(host, cli.Config, repo);
        if (!loaded.TryGetValue(out var file))
        {
            host.Err.WriteLine("error: " + CliApp.Describe(loaded.Error));
            return ExitCodes.Usage;
        }
        var catalog = CliApp.Catalog(host, warn: true);
        var sessions = CliPaths.SessionsDirectory(host);
        using var log = sessions is null ? SessionLog.Disabled : SessionLog.Create(sessions, m => host.Err.WriteLine("warning: " + m));
        var observer = new RunObserver(host.Err, log);
        var binder = new ModelBinder(file.Config, catalog, host, observer.Notice);
        var resolved = binder.Resolve(cli.Tier);
        if (!resolved.TryGetValue(out var model))
        {
            return Fail(host, log, CliApp.Describe(resolved.Error));
        }
        var runId = Guid.NewGuid().ToString("N")[..12];
        var sessionId = "developer:cli:" + runId;
        var context = ToolContext.ForWorkspace(repo);
        var options = ModelBinder.Options(model, new AgentLoopOptions
        {
            Role = AgentRole.Developer,
            Model = model.Model,
            MaxSteps = cli.MaxSteps,
            SessionId = sessionId,
            Spill = new FileOutputSpillStore(context.Sandbox.Root, sessionId),
            OnEvent = observer.Loop,
        }, cli.MaxUsd);
        if (!options.TryGetValue(out var loopOptions))
        {
            return Fail(host, log, CliApp.Describe(options.Error));
        }
        if (cli.MaxUsd is not null && model.Pricing is not null && CliApp.IsUnverified(catalog))
        {
            host.Err.WriteLine("warning: --max-usd uses catalog prices that are unverified; the cap may be off");
        }
        var store = new ModeOverrideStore(PolicyStoreFor(host, repo), cli.Mode);
        var approver = new ConsoleApprover(host, observer);
        var broker = new ApprovalBroker(_ => store, approver) { Timeout = host.ApprovalTimeout };
        approver.Broker = broker;
        const string projectId = "cli";
        var gate = new PolicyCommandGate(store, broker, approver, () => new ApprovalContext(projectId, runId, AgentRole.Developer) { ProofCommands = cli.Proof })
        {
            // M1-18c: run_command lines are PowerShell 7, parsed and checked part by part (M1-18b).
            ShellParser = ShellParser.Instance,
        };
        // M1-20: protected file writes ask through the same broker, once-only.
        context.WriteGate = gate;
        var tools = FileTools.All()
            .Append(new RunCommandTool(CommandRunners.ForCurrentOs(), gate, new RunCommandOptions
            {
                // M1-16: the variables holding the configured provider keys never reach a command, whatever their name.
            }))
            .Append(new RequestHostSetupTool(() => store.Load().Policy))
            .Select(t => (ITool)new ObservedTool(t, observer));
        var backend = new ObservedBackend(host.BackendOverride?.Invoke(model) ?? model.Backend, observer);
        log.Write("run_start", ("repo", repo), ("task", cli.Task), ("tier", cli.Tier.ToString()), ("connection", model.ConnectionId),
            ("model", model.Model), ("mode", store.Load().Policy.Mode.ToString()), ("max_usd", cli.MaxUsd), ("max_steps", loopOptions.EffectiveMaxSteps));
        host.Err.WriteLine($"kodemancer run: {model.ConnectionId}/{model.Model} ({cli.Tier}), mode {store.Load().Policy.Mode}, up to {loopOptions.EffectiveMaxSteps} steps");
        var loop = new AgentLoop(backend, new ToolRegistry(tools), context, loopOptions);
        AgentLoopResult result;
        try
        {
            result = await loop.RunAsync([ChatMessage.System(DeveloperPrompt.For(cli.Proof)), ChatMessage.User(cli.Task!)], ct).ConfigureAwait(false);
        }
        finally
        {
            broker.EndRun(projectId, runId);
        }
        observer.Outcome(result);
        if (result.FinalText is { } text)
        {
            host.Out.WriteLine(text);
        }
        if (result.Outcome is LoopOutcome.HostSetupNeeded { Request: var setup })
        {
            host.Out.Write(HostSetupText(setup));
        }
        if (log.Path is { } path)
        {
            host.Err.WriteLine("session log: " + path);
        }
        return ExitCodes.For(result.Outcome);
    }

    /// <summary>Decision Log Q2: the host-setup request, printed for the user to perform (exit code 10). Never run here.</summary>
    internal static string HostSetupText(HostSetupRequest setup)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Host setup needed (the agent will not run this; please do it yourself):");
        sb.AppendLine("  what:    " + setup.What);
        sb.AppendLine("  why:     " + setup.Why);
        sb.AppendLine("  origin:  " + setup.Origin);
        sb.AppendLine("  scope:   " + setup.ScopeCode + (setup.Scope == HostSetupScope.Machine ? " (needs administrator rights)" : string.Empty));
        sb.AppendLine("  commands:");
        foreach (var c in setup.Commands)
        {
            sb.AppendLine("    " + c);
        }
        sb.AppendLine("  verify:  " + setup.VerifyCommand);
        sb.AppendLine("Run the commands, check that the verify command succeeds, then run the task again.");
        return sb.ToString();
    }

    private static int Fail(CliHost host, SessionLog log, string message)
    {
        log.Write("error", ("message", message), ("exit_code", ExitCodes.Usage));
        host.Err.WriteLine("error: " + message);
        return ExitCodes.Usage;
    }

    /// <summary>
    /// The project's command settings (allowed/denied commands, "always" decisions) live with the user's config,
    /// never in the repo: <c>&lt;config dir&gt;/projects/&lt;sha256(repo)[16]&gt;.commands.json</c>.
    /// </summary>
    internal static IPolicyStore PolicyStoreFor(CliHost host, string repo)
    {
        if (PolicyFile(host, repo) is not { } file)
        {
            return new InMemoryPolicyStore(CommandPolicy.Empty);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return new FilePolicyStore(file);
    }

    /// <summary>The project's command settings file, or null when the config folder is unknown.</summary>
    internal static string? PolicyFile(CliHost host, string repo)
    {
        if (CliPaths.ConfigDirectory(host) is not { } dir)
        {
            return null;
        }
        var key = host.IsWindows ? repo.ToUpperInvariant() : repo;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        return Path.Combine(dir, "projects", hash + ".commands.json");
    }
}

/// <summary>The project's settings with the mode given on the command line (when given) in force.</summary>
internal sealed class ModeOverrideStore(IPolicyStore inner, PermissionMode? mode) : IPolicyStore
{
    public PolicyLoad Load()
    {
        var load = inner.Load();
        return mode is { } m && load.Warning is null ? load with { Policy = load.Policy with { Mode = m } } : load;
    }

    public bool TryAddAllowed(string pattern) => inner.TryAddAllowed(pattern);
}

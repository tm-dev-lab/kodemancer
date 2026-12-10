using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;

namespace Kodemancer.Cli;

/// <summary><c>kodemancer setup-done &lt;spec&gt; &lt;task&gt;</c> (Decision Log M1 Q2): verify a host setup and resume the task.</summary>
public static class SetupDoneCommand
{
    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var repo = Path.GetFullPath(cli.Repo ?? ".", host.CurrentDirectory);
        var opened = GitRepository.Open(repo);
        if (!opened.TryGetValue(out var main) || main.WorkingDirectory is null)
        {
            host.Err.WriteLine($"error: {repo} is not a Git repository with a working directory");
            return ExitCodes.Usage;
        }
        using var repository = main;
        var layout = WorktreeLayout.For(main, host.LocalDataRoot);
        if (!layout.TryGetValue(out var worktrees))
        {
            host.Err.WriteLine($"error: {layout.Error}");
            return ExitCodes.Usage;
        }
        var proof = new ProofOptions { Policy = RunCommand.PolicyStoreFor(host, main.WorkingDirectory).Load().Policy };
        var service = new HostSetupResume(main, worktrees, host.CommandRunner(), host.HostEnvironment, proof);
        var resumed = await service.ResumeAsync(cli.SpecId!, cli.TaskId!, ct).ConfigureAwait(false);
        if (!resumed.TryGetValue(out var task))
        {
            host.Err.WriteLine($"error: {resumed.Error.Code}: {resumed.Error.Detail}");
            return resumed.Error.Code == ProofCodes.Cancelled ? ExitCodes.Cancelled
                : resumed.Error.Code is RunnerCodes.HostSetupVerifyFailed or RunnerCodes.HostSetupVerifyWithheld ? ExitCodes.HostSetupNeeded : ExitCodes.Usage;
        }
        host.Out.WriteLine($"host setup verified: task {task.TaskId} resumes as {task.Status}; run the delivery again to continue");
        return ExitCodes.Done;
    }
}

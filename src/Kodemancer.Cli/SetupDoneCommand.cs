using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Hosting.Delivery;

namespace Kodemancer.Cli;

/// <summary><c>kodemancer setup-done &lt;spec&gt; &lt;task&gt;</c> (Decision Log M1 Q2): verify a host setup and resume the task.</summary>
public static class SetupDoneCommand
{
    public static async Task<int> ExecuteAsync(CliArgs cli, CliHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(host);
        var resumed = await SetupDoneService.ResumeAsync(host.Context, cli.Repo, cli.SpecId!, cli.TaskId!, ct).ConfigureAwait(false);
        if (!resumed.TryGetValue(out var task))
        {
            host.Err.WriteLine($"error: {resumed.Error.Message}");
            return resumed.Error.Code == ProofCodes.Cancelled ? ExitCodes.Cancelled
                : resumed.Error.Code is RunnerCodes.HostSetupVerifyFailed or RunnerCodes.HostSetupVerifyWithheld ? ExitCodes.HostSetupNeeded : ExitCodes.Usage;
        }
        host.Out.WriteLine($"host setup verified: task {task.TaskId} resumes as {task.Status}; run the delivery again to continue");
        return ExitCodes.Done;
    }
}

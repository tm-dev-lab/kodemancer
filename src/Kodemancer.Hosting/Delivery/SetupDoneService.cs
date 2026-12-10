using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Git;
using Kodemancer.Core.Git.Worktrees;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>
/// <c>setup-done &lt;spec&gt; &lt;task&gt;</c> (Decision Log M1 Q2; moved by M3-02): verify a host setup and resume the task.
/// A failure keeps the resume's own code (<see cref="ProofCodes.Cancelled"/>, <see cref="RunnerCodes.HostSetupVerifyFailed"/>...).
/// </summary>
public static class SetupDoneService
{
    public static async Task<Result<TaskState, HostingError>> ResumeAsync(HostContext host, string? repo, string specId, string taskId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        var full = Path.GetFullPath(repo ?? ".", host.CurrentDirectory);
        var opened = GitRepository.Open(full);
        if (!opened.TryGetValue(out var main) || main.WorkingDirectory is null)
            return HostingError.Of($"{full} is not a Git repository with a working directory");
        using var repository = main;
        var layout = WorktreeLayout.For(main, host.LocalDataRoot);
        if (!layout.TryGetValue(out var worktrees))
            return HostingError.Of(layout.Error.ToString());
        var proof = new ProofOptions { Policy = ProjectPolicy.StoreFor(host, main.WorkingDirectory).Load().Policy };
        var service = new HostSetupResume(main, worktrees, host.CommandRunner(), host.HostEnvironment, proof);
        var resumed = await service.ResumeAsync(specId, taskId, ct).ConfigureAwait(false);
        return resumed.TryGetValue(out var task) ? task : new HostingError(resumed.Error.Code, $"{resumed.Error.Code}: {resumed.Error.Detail}");
    }
}

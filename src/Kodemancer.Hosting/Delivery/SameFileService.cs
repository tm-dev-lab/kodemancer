using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Hosting.Delivery;

/// <summary>
/// M3-39: the person's answer to "you and the AI changed the same file" and Restore, for the app (and the CLI). The answer is
/// recorded under the feature's run lock; the app then starts the feature's run, which applies it and checks every goal again.
/// No model is called here. Results, never exceptions for expected failures.
/// </summary>
public static class SameFileService
{
    /// <param name="shown">The question's fingerprint as the person saw it: a question that changed since is refused.</param>
    public static Result<SameFileState, HostingError> Answer(HostContext host, string repo, string specId, IReadOnlyDictionary<string, SameFileChoice> choices,
        string? shown)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return WithRunner(host, repo, specId, runner => runner.AnswerSameFile(specId, choices, shown));
    }

    /// <summary>Puts a backup's exact bytes back in the project folder (never committed, no branch moved).</summary>
    public static Result<FileBackup, HostingError> Restore(HostContext host, string repo, string specId, string backupId) =>
        WithRunner(host, repo, specId, runner => runner.RestoreBackup(specId, backupId));

    private static Result<T, HostingError> WithRunner<T>(HostContext host, string repo, string specId, Func<DeliveryRunner, Result<T, DeliveryError>> act)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!DeliveryIds.IsValid(specId))
            return HostingError.Of("invalid feature id");
        var opened = DeliveryRepo.Open(host, repo);
        if (!opened.TryGetValue(out var main))
            return HostingError.Of(opened.Error);
        using (main)
        {
            var paths = new DeliveryPaths(main.WorkingDirectory ?? main.OpenedPath);
            var built = DeliveryComposer.Build(new DeliverySettings(specId), host, main, paths, binder: null);
            if (!built.TryGetValue(out var runner))
                return HostingError.Of(built.Error);
            var done = act(runner);
            return done.TryGetValue(out var value) ? value : new HostingError(done.Error.Code, done.Error.Detail);
        }
    }
}

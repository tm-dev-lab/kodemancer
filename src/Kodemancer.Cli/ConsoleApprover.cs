using Kodemancer.Core.Permissions;

namespace Kodemancer.Cli;

/// <summary>
/// Answers the broker's approval requests on the console (BLUEPRINT 4.1, LTP-074..LTP-078): allow once, allow for
/// this run, always (saved to the project's command settings when LTP-079 allows it), or deny. No answer before the
/// timeout is Deny (the broker's own timeout, LTP-076). With non-interactive stdin every request is denied at once
/// with a message saying why. Prompts are shown one at a time, and only a line typed after a prompt is shown can
/// answer it (lines typed earlier are discarded, never read as an allow).
/// </summary>
public sealed class ConsoleApprover(CliHost host, RunObserver observer) : IPermissionEventSink
{
    private readonly Lock _gate = new();

    public IApprovalBroker? Broker { get; set; }

    /// <summary>Completes when every prompt started so far has been answered (tests).</summary>
    public Task Idle => _pending;

    private Task _pending = Task.CompletedTask;

    public void Publish(PermissionEvent permissionEvent)
    {
        observer.Publish(permissionEvent);
        if (permissionEvent is not PermissionRequested { Request: var request } || Broker is not { } broker)
        {
            return;
        }
        if (!host.Input.IsInteractive)
        {
            observer.Progress($"  approval needed for `{request.Command}`, but stdin is not interactive: denied. "
                + "Run in a terminal, add the command to the project's allowed_commands, or use --mode full-auto.");
            broker.Resolve(request.ProjectId, request.RequestId, ApprovalDecision.Deny);
            return;
        }
        Task previous;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            // One prompt at a time: each waits for the previous one.
            previous = _pending;
            _pending = done.Task;
        }
        _ = AskAfterAsync(previous, broker, request, done);
    }

    /// <summary>
    /// Shows the prompt as soon as the previous one is answered: inline when none is pending. It used to be queued
    /// on the thread pool, so on a busy machine the broker's timeout (LTP-076, already running) could expire
    /// before the prompt was ever shown, denying a command the human never saw.
    /// </summary>
    private async Task AskAfterAsync(Task previous, IApprovalBroker broker, PendingApproval request, TaskCompletionSource done)
    {
        try
        {
            await previous.ConfigureAwait(false);
            await AskAsync(broker, request).ConfigureAwait(false);
        }
        finally
        {
            done.SetResult();
        }
    }

    private async Task AskAsync(IApprovalBroker broker, PendingApproval request)
    {
        // LTP-076: only a line typed after this prompt is shown may answer it. Anything typed ahead (a stray or
        // pasted line, an answer to an earlier prompt that already timed out) is dropped here and again by the
        // read, which ignores lines older than itself, so a forgotten prompt never becomes an implicit allow.
        host.Input.DiscardPending();
        var always = request.AlwaysAllowed ? "  [a] always" : string.Empty;
        observer.Progress($"? approve command: {request.Command}");
        observer.Progress($"  [o] allow once  [r] allow for this run{always}  [d] deny   (no answer in {host.ApprovalTimeout.TotalSeconds:0}s = deny)");
        if (!request.AlwaysAllowed && request.AlwaysDeniedReason is { } why)
        {
            observer.Progress($"  (always is not offered: {why})");
        }
        var line = await host.Input.ReadLineAsync(host.ApprovalTimeout, CancellationToken.None).ConfigureAwait(false);
        var decision = Decide(line, request.AlwaysAllowed);
        var result = broker.Resolve(request.ProjectId, request.RequestId, decision);
        observer.Progress(result.Status == ResolveStatus.Resolved
            ? $"  -> {result.Applied}{(result.Persisted ? " (saved)" : string.Empty)}"
            : "  -> denied (the request had already ended)");
    }

    /// <summary>Maps an answer to a decision; anything unknown, empty or missing is Deny.</summary>
    public static ApprovalDecision Decide(string? line, bool alwaysAllowed) => line?.Trim().ToLowerInvariant() switch
    {
        "o" or "once" or "y" or "yes" => ApprovalDecision.Once,
        "r" or "run" => ApprovalDecision.Run,
        "a" or "always" when alwaysAllowed => ApprovalDecision.Always,
        _ => ApprovalDecision.Deny,
    };
}

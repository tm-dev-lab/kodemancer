using Kodemancer.Core.Permissions;

namespace Kodemancer.Cli;

/// <summary>
/// Answers the broker's approval requests on the console (BLUEPRINT 4.1, LTP-074..LTP-078): allow once, allow for
/// this run, always (saved to the project's command settings when LTP-079 allows it), or deny. A prompt waits for its
/// answer (market audit Q3); it ends when the request is resolved elsewhere (Ctrl+C, Stop), and only an optional
/// host timeout denies. A once-only request (market audit Q7) shows its reason and offers only once or deny. With
/// non-interactive stdin every request is denied at once with a message saying why. Prompts are shown one at a time, and only a line typed after a prompt is shown can
/// answer it (lines typed earlier are discarded, never read as an allow).
/// </summary>
public sealed class ConsoleApprover(CliHost host, RunObserver observer) : IPermissionEventSink
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, CancellationTokenSource> _open = new(StringComparer.Ordinal);

    public IApprovalBroker? Broker { get; set; }

    /// <summary>Completes when every prompt started so far has been answered (tests).</summary>
    public Task Idle => _pending;

    private Task _pending = Task.CompletedTask;

    public void Publish(PermissionEvent permissionEvent)
    {
        observer.Publish(permissionEvent);
        if (permissionEvent is PermissionResolved resolved)
        {
            // The request ended elsewhere (Stop, cancellation, timeout): stop waiting for its answer.
            lock (_gate)
            {
                if (_open.TryGetValue(resolved.RequestId, out var open))
                {
                    open.Cancel();
                }
            }
            return;
        }
        if (permissionEvent is not PermissionRequested { Request: var request } || Broker is not { } broker)
        {
            return;
        }
        if (!host.Input.IsInteractive)
        {
            observer.Progress(request.IsFileWrite
                ? $"  approval needed to change `{request.Command}` ({request.Reason}), but stdin is not interactive: denied. Run in a terminal."
                : $"  approval needed for `{request.Command}`, but stdin is not interactive: denied. "
                    + "Run in a terminal, add the command to the project's allowed_commands, or use --mode full-auto.");
            broker.Resolve(request.ProjectId, request.RequestId, ApprovalDecision.Deny);
            return;
        }
        Task previous;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new CancellationTokenSource();
        lock (_gate)
        {
            _open[request.RequestId] = ended;
            // One prompt at a time: each waits for the previous one.
            previous = _pending;
            _pending = done.Task;
        }
        _ = AskAfterAsync(previous, broker, request, done, ended);
    }

    /// <summary>
    /// Shows the prompt as soon as the previous one is answered: inline when none is pending. It used to be queued
    /// on the thread pool, so on a busy machine the broker's timeout (LTP-076, already running) could expire
    /// before the prompt was ever shown, denying a command the human never saw.
    /// </summary>
    private async Task AskAfterAsync(Task previous, IApprovalBroker broker, PendingApproval request, TaskCompletionSource done, CancellationTokenSource ended)
    {
        try
        {
            await previous.ConfigureAwait(false);
            if (!ended.IsCancellationRequested)
            {
                await AskAsync(broker, request, ended.Token).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_gate)
            {
                _open.Remove(request.RequestId);
            }
            ended.Dispose();
            done.SetResult();
        }
    }

    private async Task AskAsync(IApprovalBroker broker, PendingApproval request, CancellationToken ended)
    {
        // LTP-076: only a line typed after this prompt is shown may answer it. Anything typed ahead (a stray or
        // pasted line, an answer to an earlier prompt that already timed out) is dropped here and again by the
        // read, which ignores lines older than itself, so a forgotten prompt never becomes an implicit allow.
        host.Input.DiscardPending();
        var always = request.AlwaysAllowed ? "  [a] always" : string.Empty;
        var limit = host.ApprovalTimeout is { } t ? $"   (no answer in {t.TotalSeconds:0}s = deny)" : string.Empty;
        // M1-20: a protected file change shows the tool and the relative path; it is always once-only.
        observer.Progress(request.IsFileWrite ? $"? approve file change: {request.Command}" : $"? approve command: {request.Command}");
        if (request.Reason is { } reason)
        {
            observer.Progress($"  asked because {reason}");
        }
        if (request.OnceOnly)
        {
            observer.Progress($"  [o] allow once  [d] deny{limit}");
        }
        else
        {
            observer.Progress($"  [o] allow once  [r] allow for this run{always}  [d] deny{limit}");
            if (!request.AlwaysAllowed && request.AlwaysDeniedReason is { } why)
            {
                observer.Progress($"  (always is not offered: {why})");
            }
        }
        var line = await host.Input.ReadLineAsync(host.ApprovalTimeout ?? Timeout.InfiniteTimeSpan, ended).ConfigureAwait(false);
        if (ended.IsCancellationRequested)
        {
            observer.Progress("  -> denied (the request had already ended)");
            return;
        }
        var decision = Decide(line, request.AlwaysAllowed, request.OnceOnly);
        var result = broker.Resolve(request.ProjectId, request.RequestId, decision);
        observer.Progress(result.Status == ResolveStatus.Resolved
            ? $"  -> {result.Applied}{(result.Persisted ? " (saved)" : string.Empty)}"
            : "  -> denied (the request had already ended)");
    }

    /// <summary>Maps an answer to a decision; anything unknown, empty or missing is Deny.</summary>
    public static ApprovalDecision Decide(string? line, bool alwaysAllowed, bool onceOnly = false) => line?.Trim().ToLowerInvariant() switch
    {
        "o" or "once" or "y" or "yes" => ApprovalDecision.Once,
        "r" or "run" when !onceOnly => ApprovalDecision.Run,
        "a" or "always" when alwaysAllowed => ApprovalDecision.Always,
        _ => ApprovalDecision.Deny,
    };
}

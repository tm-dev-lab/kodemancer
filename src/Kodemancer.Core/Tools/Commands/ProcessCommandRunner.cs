using System.Diagnostics;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>A started process tree as the shared runner logic sees it.</summary>
internal interface IRunningCommand : IDisposable
{
    Stream Stdout { get; }

    Stream Stderr { get; }

    /// <summary>Completes with the main process exit code when it exits.</summary>
    Task<int> Exit { get; }

    /// <summary>Completes when an enforced limit trips (Windows Job notification); never completes elsewhere.</summary>
    Task<CommandTermination> LimitTripped { get; }

    /// <summary>Kills every process in the tree. Idempotent; safe after exit.</summary>
    void KillTree();
}

/// <summary>
/// Shared run logic: continuous draining of both pipes into bounded buffers (LTP-061), heartbeat
/// (LTP-065), timeout with partial output (LTP-059), cancellation and whole-tree kill (LTP-062),
/// and the limit verdict (LTP-064). Subclasses only start the process tree.
/// </summary>
public abstract class ProcessCommandRunner : ICommandRunner
{
    private const int ReadChunk = 16 * 1024;

    /// <summary>After the main process exits, how long grandchildren may keep the pipes before the tree is killed (LTP-062 Windows note).</summary>
    public TimeSpan DrainGrace { get; init; } = TimeSpan.FromMilliseconds(250);

    /// <summary>How long to wait for exit and pipe EOF after a kill before giving up on them.</summary>
    public TimeSpan KillWait { get; init; } = TimeSpan.FromSeconds(5);

    public async Task<CommandResult> RunAsync(CommandSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (CheckTimings(spec) is { } invalid)
        {
            return CommandResult.StartFailure(invalid, spec);
        }
        if (ct.IsCancellationRequested)
        {
            return new CommandResult { Termination = CommandTermination.Cancelled, Limits = spec.Limits, Timeout = spec.Timeout };
        }
        var started = Start(spec);
        if (!started.TryGetValue(out var running))
        {
            return CommandResult.StartFailure(started.Error, spec);
        }
        using (running)
        {
            return await RunStartedAsync(spec, running, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Longest accepted time limit; also keeps <see cref="CancellationTokenSource.CancelAfter(TimeSpan)"/> in range.</summary>
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromHours(24);

    /// <summary>Null when the timeout and heartbeat interval are usable; otherwise why not.</summary>
    public static string? CheckTimings(CommandSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Timeout <= TimeSpan.Zero || spec.Timeout > MaxTimeout)
        {
            return $"invalid time limit {spec.Timeout}: it must be above zero and at most {MaxTimeout}";
        }
        if (spec.HeartbeatInterval <= TimeSpan.Zero || spec.HeartbeatInterval > MaxTimeout)
        {
            return $"invalid heartbeat interval {spec.HeartbeatInterval}: it must be above zero and at most {MaxTimeout}";
        }
        return null;
    }

    private protected abstract Result<IRunningCommand, string> Start(CommandSpec spec);

    private async Task<CommandResult> RunStartedAsync(CommandSpec spec, IRunningCommand running, CancellationToken ct)
    {
        // LTP-059/065: the clock and the heartbeat's elapsed time start at the actual process start.
        var clock = Stopwatch.StartNew();
        var stdout = new HeadTailBuffer();
        var stderr = new HeadTailBuffer();
        var progress = new ProgressTracker();
        using var pumpCts = new CancellationTokenSource();
        var pumps = Task.WhenAll(
            Task.Run(() => PumpAsync(running.Stdout, stdout, progress, 0, pumpCts.Token), CancellationToken.None),
            Task.Run(() => PumpAsync(running.Stderr, stderr, progress, 1, pumpCts.Token), CancellationToken.None));
        using var heartbeatCts = new CancellationTokenSource();
        var heartbeat = spec.OnProgress is { } onProgress
            ? HeartbeatAsync(spec, onProgress, () => stdout.TotalBytes + stderr.TotalBytes, progress, clock, heartbeatCts.Token)
            : Task.CompletedTask;

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stop.CancelAfter(spec.Timeout);
        var stopped = Task.Delay(Timeout.InfiniteTimeSpan, stop.Token).ContinueWith(
            static _ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        var first = await Task.WhenAny(running.Exit, running.LimitTripped, stopped).ConfigureAwait(false);
        TimeSpan duration;
        CommandTermination termination;
        if (first == running.Exit)
        {
            duration = clock.Elapsed;
            termination = CommandTermination.Exited;
            // LTP-062 Windows note: let grandchildren flush through inherited handles briefly, then kill what is left.
            await Task.WhenAny(pumps, Task.Delay(DrainGrace, CancellationToken.None)).ConfigureAwait(false);
            running.KillTree();
        }
        else
        {
            running.KillTree();
            duration = clock.Elapsed;
            termination = first == running.LimitTripped ? running.LimitTripped.Result
                : ct.IsCancellationRequested ? CommandTermination.Cancelled
                : CommandTermination.TimedOut;
        }
        await WaitQuietly(running.Exit, "exit").ConfigureAwait(false);
        if (!await WaitQuietly(pumps, "pipe drain").ConfigureAwait(false))
        {
            // A process outside the tree still holds a pipe; stop reading and report what we have.
            await pumpCts.CancelAsync().ConfigureAwait(false);
        }
        await heartbeatCts.CancelAsync().ConfigureAwait(false);
        await heartbeat.ConfigureAwait(false);

        var evidence = LimitEvidence.None;
        if (running.LimitTripped.IsCompletedSuccessfully && termination == CommandTermination.Exited)
        {
            // The job may terminate the tree before the exit wins the race above.
            termination = running.LimitTripped.Result;
        }
        if (termination is CommandTermination.MemoryLimit or CommandTermination.ProcessLimit)
        {
            evidence = LimitEvidence.JobNotification;
        }
        var exitCode = running.Exit.IsCompletedSuccessfully ? running.Exit.Result : (int?)null;
        var (outText, outCut) = stdout.Capture();
        var (errText, errCut) = stderr.Capture();
        if (termination == CommandTermination.Exited && exitCode is not 0
            && LimitMarkers.Classify(errText + "\n" + outText) is { } suspected)
        {
            termination = suspected;
            evidence = LimitEvidence.OutputMarkers;
        }
        return new CommandResult
        {
            Termination = termination,
            ExitCode = exitCode,
            Stdout = outText,
            Stderr = errText,
            StdoutCut = outCut,
            StderrCut = errCut,
            StdoutBytes = stdout.TotalBytes,
            StderrBytes = stderr.TotalBytes,
            Duration = duration,
            Timeout = spec.Timeout,
            Limits = spec.Limits,
            LimitEvidence = evidence,
        };
    }

    /// <summary>LTP-061: reads continuously so a pipe never fills and stalls the child.</summary>
    private static async Task PumpAsync(Stream stream, HeadTailBuffer buffer, ProgressTracker progress, int index, CancellationToken ct)
    {
        var chunk = new byte[ReadChunk];
        try
        {
            while (true)
            {
                var n = await stream.ReadAsync(chunk, ct).ConfigureAwait(false);
                if (n == 0)
                {
                    return;
                }
                buffer.Append(chunk.AsSpan(0, n));
                progress.Feed(index, chunk.AsSpan(0, n));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Abandoned after the kill wait; the capture so far is reported.
        }
        catch (ObjectDisposedException)
        {
            // The stream was closed under us after the run ended.
        }
        catch (IOException ex)
        {
            Trace.TraceWarning($"command output pipe failed: {ex.Message}");
        }
    }

    private static async Task HeartbeatAsync(
        CommandSpec spec, Action<CommandProgress> onProgress, Func<long> bytes, ProgressTracker progress, Stopwatch clock, CancellationToken ct)
    {
        using var timer = new PeriodicTimer(spec.HeartbeatInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                onProgress(new CommandProgress(bytes(), progress.LastLine, clock.Elapsed, spec.Timeout));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The command finished.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A UI callback failure must not break the command; it is logged, not swallowed.
            Trace.TraceError($"command progress callback failed: {ex}");
        }
    }

    private async Task<bool> WaitQuietly(Task task, string what)
    {
        try
        {
            await task.WaitAsync(KillWait).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            Trace.TraceWarning($"command {what} did not finish within {KillWait} after the kill");
            return false;
        }
    }
}

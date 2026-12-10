using System.Diagnostics;
using System.Threading.Channels;

namespace Kodemancer.Cli;

/// <summary>Console input for approval prompts. Tests inject a scripted one.</summary>
public interface IConsoleInput
{
    /// <summary>True when a human can answer (stdin is a terminal, not redirected).</summary>
    bool IsInteractive { get; }

    /// <summary>
    /// Drops every line typed before now (LTP-076): a line typed after an earlier prompt timed out, or pasted or
    /// typed ahead, must never answer a prompt the user has not seen yet.
    /// </summary>
    void DiscardPending();

    /// <summary>The next line typed after this call, or null on timeout, end of input or cancellation.</summary>
    Task<string?> ReadLineAsync(TimeSpan timeout, CancellationToken ct);

    /// <summary>
    /// M1-19 `key set`: a secret typed without echo (interactive), or one line of a redirected stdin (scripting).
    /// Null at end of input.
    /// </summary>
    string? ReadSecret();
}

/// <summary>
/// Lines stamped with their arrival time. A read only returns a line that arrived at or after the moment it was
/// asked for; older ones are dropped, so a buffered line can never answer a later prompt (LTP-076: a forgotten
/// prompt must never become an implicit allow).
/// </summary>
public sealed class StampedLineBuffer
{
    private readonly Channel<(string Line, long At)> _lines = Channel.CreateUnbounded<(string, long)>(
        new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Adds a line stamped with the current time.</summary>
    public void Add(string line) => _lines.Writer.TryWrite((line, Stopwatch.GetTimestamp()));

    /// <summary>End of input: pending and later reads return null.</summary>
    public void Complete() => _lines.Writer.TryComplete();

    /// <summary>Drops every buffered line; returns how many were dropped.</summary>
    public int DiscardPending()
    {
        var dropped = 0;
        while (_lines.Reader.TryRead(out _))
        {
            dropped++;
        }
        return dropped;
    }

    /// <summary>The first line that arrived at or after <paramref name="notBefore"/> (a <see cref="Stopwatch"/> timestamp).</summary>
    public async Task<string?> ReadAfterAsync(long notBefore, TimeSpan timeout, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(timeout);
        try
        {
            while (true)
            {
                var (line, at) = await _lines.Reader.ReadAsync(linked.Token).ConfigureAwait(false);
                if (at >= notBefore)
                {
                    return line;
                }
            }
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }
}

/// <summary>
/// Reads stdin lines through one background pump, so a prompt that timed out does not leave a reader that steals
/// the next answer; the stamped buffer drops whatever was typed before the prompt that reads it.
/// </summary>
internal sealed class SystemConsoleInput : IConsoleInput
{
    private readonly Lazy<StampedLineBuffer> _lines = new(StartPump);

    public bool IsInteractive => !Console.IsInputRedirected;

    public void DiscardPending() => _lines.Value.DiscardPending();

    public Task<string?> ReadLineAsync(TimeSpan timeout, CancellationToken ct) =>
        _lines.Value.ReadAfterAsync(Stopwatch.GetTimestamp(), timeout, ct);

    public string? ReadSecret()
    {
        if (Console.IsInputRedirected)
        {
            return Console.In.ReadLine();
        }
        var typed = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true); // no echo
            if (key.Key == ConsoleKey.Enter)
            {
                Console.Error.WriteLine();
                return typed.ToString();
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (typed.Length > 0)
                {
                    typed.Length--;
                }
                continue;
            }
            if (!char.IsControl(key.KeyChar))
            {
                typed.Append(key.KeyChar);
            }
        }
    }

    private static StampedLineBuffer StartPump()
    {
        var buffer = new StampedLineBuffer();
        var thread = new Thread(() =>
        {
            try
            {
                while (Console.In.ReadLine() is { } line)
                {
                    buffer.Add(line);
                }
            }
            catch (IOException e)
            {
                // stdin closed or broken: no more answers, every later prompt times out to Deny
                Trace.TraceWarning($"stdin reader stopped: {e.Message}");
            }
            buffer.Complete();
        })
        { IsBackground = true, Name = "kodemancer-stdin" };
        thread.Start();
        return buffer;
    }
}

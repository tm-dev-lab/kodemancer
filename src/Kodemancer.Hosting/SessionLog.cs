using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Hosting;

/// <summary>
/// One JSONL file per run: <c>{"ts":..,"type":..,...}</c> per line. Every string value passes through
/// <see cref="SecretRedactor"/> before it is written (LTP-077); a redaction that times out withholds the text (<see cref="LogTail"/>). M3-22b: each line is appended and the file closed again, so a
/// killed run keeps its log and a log shared by the runner and the task's sessions needs no owner to close it. The file is
/// bounded (<see cref="MaxBytes"/>): past it one <c>log_truncated</c> line is written, then only the lines that explain a
/// stop (<see cref="Essential"/>) are kept, up to <see cref="ReserveBytes"/> more. Never throws to the caller after creation:
/// a write failure disables the log and is reported once.
/// </summary>
public sealed class SessionLog : IDisposable
{
    /// <summary>M3-22b: the size of one log file before it is truncated.</summary>
    public const long DefaultMaxBytes = 8L * 1024 * 1024;

    /// <summary>M3-22b: room kept past the limit for the lines that explain a stop.</summary>
    public const long ReserveBytes = 256L * 1024;

    public const string TruncatedType = "log_truncated";

    /// <summary>M3-22b: line types still written past the limit (how a session or task ended and why).</summary>
    public static readonly IReadOnlySet<string> Essential = new HashSet<string>(StringComparer.Ordinal)
    {
        "session_end", "outcome", "plan_end", "blocked", "needs_you", "question", "command_denied", "task_rewritten", "task_status",
        "setup_result", "run_result", "run_end", "rewrite_refused",
    };

    private readonly Lock _gate = new();
    private readonly Action<string>? _onFailure;
    private bool _failed;
    private readonly Func<string, Stream> _open;
    private bool _truncated;
    private long _bytes;
    private int _dropped;

    private SessionLog(string? path, Action<string>? onFailure, long maxBytes, Func<string, Stream>? open = null)
    {
        Path = path;
        _onFailure = onFailure;
        MaxBytes = maxBytes;
        _open = open ?? (p => new FileStream(p, FileMode.Open, FileAccess.Write, FileShare.ReadWrite));
    }

    /// <summary>The file, or null when no log is kept.</summary>
    public string? Path { get; }

    public long MaxBytes { get; }

    public static SessionLog Disabled { get; } = new(null, null, 0);

    /// <summary>
    /// Creates <c>&lt;dir&gt;/&lt;utc time&gt;-&lt;random&gt;.jsonl</c>. On Unix the file is created 0600 (and a new
    /// folder 0700): the log holds the task and tool output. On Windows the per-user folder's default ACL applies.
    /// </summary>
    /// <param name="onFailure">Told once when the log stops; without it the stop is a trace warning (never silent).</param>
    /// <param name="open">How the file is opened for each line (tests make it fail); null opens it for append.</param>
    public static SessionLog Create(string directory, Action<string>? onFailure = null, long maxBytes = DefaultMaxBytes, Func<string, Stream>? open = null)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read };
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        var name = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8] + ".jsonl";
        var path = System.IO.Path.Combine(directory, name);
        new FileStream(path, options).Dispose();
        return new SessionLog(path, onFailure, maxBytes, open);
    }

    /// <summary>Writes one line. Values: string, bool, numbers, null, or string lists.</summary>
    public void Write(string type, params (string Name, object? Value)[] fields)
    {
        if (Path is null)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(fields);
        var now = DateTimeOffset.UtcNow;
        var line = Format(type, fields, now) + "\n";
        lock (_gate)
        {
            if (_failed)
            {
                return;
            }
            var size = Encoding.UTF8.GetByteCount(line);
            if (_truncated || _bytes + size > MaxBytes)
            {
                if (!_truncated)
                {
                    _truncated = true;
                    Append(Format(TruncatedType, [("limit_bytes", MaxBytes),
                        ("note", "the log reached its size limit; later lines are not kept, except those that say how the task or session ended")], now) + "\n");
                }
                if (!Essential.Contains(type) || _bytes + size > MaxBytes + ReserveBytes)
                {
                    return;
                }
            }
            Append(line);
        }
    }

    /// <summary>
    /// Opens the file, appends the line and closes it. A file another process holds (a reader that shares no write access, on
    /// Windows) is tried a few times, then that line is dropped; <see cref="MaxDroppedLines"/> dropped in a row, a removed file
    /// or a refused access stop the log, reported once.
    /// </summary>
    private void Append(string line)
    {
        var bytes = new UTF8Encoding(false).GetBytes(line);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // Open, never create: a file removed under the log stops it rather than coming back without its 0600 mode.
                using var stream = _open(Path!);
                stream.Seek(0, SeekOrigin.End);
                stream.Write(bytes);
                _bytes += bytes.Length;
                _dropped = 0;
                return;
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            {
                Stop($"session log stopped: {e.Message}");
                return;
            }
            catch (IOException e) when (attempt < AppendAttempts)
            {
                Trace.TraceWarning($"session log busy, retrying: {e.Message}");
                Thread.Sleep(25 * attempt);
            }
            catch (IOException e)
            {
                Trace.TraceWarning($"session log line dropped: {e.Message}");
                if (++_dropped >= MaxDroppedLines)
                    Stop($"session log stopped: {_dropped} lines in a row could not be written ({e.Message})");
                return;
            }
        }
    }

    /// <summary>Turns the log off and says so once: to the caller's handler, or as a trace warning when it gave none.</summary>
    private void Stop(string message)
    {
        _failed = true;
        if (_onFailure is { } report)
            report(message);
        else
            Trace.TraceWarning($"{message} ({Path})");
    }

    /// <summary>Tries of one line against a file another process holds (a reader without write sharing).</summary>
    private const int AppendAttempts = 4;

    /// <summary>Lines dropped in a row before the log stops (a full disk, a file held for good).</summary>
    public const int MaxDroppedLines = 2;

    /// <summary>The JSON text of one line (redacted), exposed for tests.</summary>
    public static string Format(string type, IReadOnlyList<(string Name, object? Value)> fields, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(fields);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("ts", at.ToString("O", CultureInfo.InvariantCulture));
            json.WriteString("type", type);
            foreach (var (name, value) in fields)
            {
                json.WritePropertyName(name);
                WriteValue(json, value);
            }
            json.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteValue(Utf8JsonWriter json, object? value)
    {
        switch (value)
        {
            case null:
                json.WriteNullValue();
                break;
            case string s:
                json.WriteStringValue(LogTail.Redacted(s));
                break;
            case bool b:
                json.WriteBooleanValue(b);
                break;
            case int i:
                json.WriteNumberValue(i);
                break;
            case long l:
                json.WriteNumberValue(l);
                break;
            case uint u:
                json.WriteNumberValue(u);
                break;
            case decimal d:
                json.WriteNumberValue(d);
                break;
            case double d:
                json.WriteNumberValue(d);
                break;
            case IEnumerable<string> list:
                json.WriteStartArray();
                foreach (var item in list)
                {
                    json.WriteStringValue(LogTail.Redacted(item));
                }
                json.WriteEndArray();
                break;
            default:
                json.WriteStringValue(LogTail.Redacted(Convert.ToString(value, CultureInfo.InvariantCulture)));
                break;
        }
    }

    /// <summary>Closes the log: later writes are dropped (nothing stays open between writes).</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _failed = true;
        }
    }
}

/// <summary>Session logs of a delivery, under <c>.kodemancer/logs/&lt;spec&gt;/&lt;task&gt;/</c> (git-ignored).</summary>
public static class SessionLogs
{
    /// <summary>M2-13 review F-02: a log only ever lands in a git-ignored folder; without the ignore file, no log.</summary>
    public static SessionLog For(DeliveryPaths paths, string spec, string task)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (!paths.EnsureGitIgnore().IsSuccess)
            return SessionLog.Disabled;
        try
        {
            return SessionLog.Create(System.IO.Path.Combine(paths.Root, "logs", spec, task));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return SessionLog.Disabled;
        }
    }

    /// <summary>Writes each loop event to <paramref name="log"/>, as the CLI's observer does.</summary>
    public static Action<LoopEvent> LoopEvents(SessionLog log) => e =>
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e is LoopEvent.ToolCalled call)
        {
            ToolCall(log, call);
            return;
        }
        if (e is LoopEvent.ToolStarted)
            return; // M3-22j: for the live Board only; the tool_call line follows with the redacted summary
        log.Write("loop_event", ("event", e.GetType().Name), ("detail", e.ToString()));
    };

    /// <summary>
    /// M3-22b: one tool call: the tool, a short argument summary, ok / denied / failed with the reason, and for a command its exit
    /// code, how it ended, its duration and output tail (already redacted then bounded in Core; redacted again here).
    /// </summary>
    private static void ToolCall(SessionLog log, LoopEvent.ToolCalled call) =>
        log.Write("tool_call", ("call_id", call.CallId), ("tool", call.Tool), ("args", call.Arguments), ("outcome", call.Outcome),
            ("reason_code", call.ReasonCode), ("reason", call.Reason), ("elapsed_ms", call.ElapsedMs), ("exit_code", call.Command?.ExitCode),
            ("termination", call.Command?.Termination), ("duration_ms", call.Command?.DurationMs), ("output_tail", call.OutputTail));
}

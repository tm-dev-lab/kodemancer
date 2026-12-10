using System.Globalization;
using System.Text;
using System.Text.Json;
using Kodemancer.Core.Agents;
using Kodemancer.Core.Delivery;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Hosting;

/// <summary>
/// One JSONL file per run: <c>{"ts":..,"type":..,...}</c> per line. Every string value passes through
/// <see cref="SecretRedactor"/> before it is written (LTP-077). Lines are flushed as written so a killed run keeps
/// its log. Never throws to the caller after creation: a write failure disables the log and is reported once.
/// </summary>
public sealed class SessionLog : IDisposable
{
    private readonly Lock _gate = new();
    private readonly StreamWriter? _writer;
    private readonly Action<string>? _onFailure;
    private bool _failed;

    private SessionLog(string? path, StreamWriter? writer, Action<string>? onFailure)
    {
        Path = path;
        _writer = writer;
        _onFailure = onFailure;
    }

    /// <summary>The file, or null when no log is kept.</summary>
    public string? Path { get; }

    public static SessionLog Disabled { get; } = new(null, null, null);

    /// <summary>
    /// Creates <c>&lt;dir&gt;/&lt;utc time&gt;-&lt;random&gt;.jsonl</c>. On Unix the file is created 0600 (and a new
    /// folder 0700): the log holds the task and tool output. On Windows the per-user folder's default ACL applies.
    /// </summary>
    public static SessionLog Create(string directory, Action<string>? onFailure = null)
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
        var stream = new FileStream(path, options);
        return new SessionLog(path, new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true }, onFailure);
    }

    /// <summary>Writes one line. Values: string, bool, numbers, null, or string lists.</summary>
    public void Write(string type, params (string Name, object? Value)[] fields)
    {
        if (_writer is null)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(fields);
        var line = Format(type, fields, DateTimeOffset.UtcNow);
        lock (_gate)
        {
            if (_failed)
            {
                return;
            }
            try
            {
                _writer.WriteLine(line);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                _failed = true;
                _onFailure?.Invoke($"session log stopped: {e.Message}");
            }
        }
    }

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
                json.WriteStringValue(SecretRedactor.Redact(s));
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
                    json.WriteStringValue(SecretRedactor.Redact(item));
                }
                json.WriteEndArray();
                break;
            default:
                json.WriteStringValue(SecretRedactor.Redact(Convert.ToString(value, CultureInfo.InvariantCulture)));
                break;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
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
        log.Write("loop_event", ("event", e.GetType().Name), ("detail", e.ToString()));
    };
}

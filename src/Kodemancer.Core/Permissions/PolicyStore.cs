using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kodemancer.Core.Permissions;

/// <summary>
/// The current policy and, when the settings were unreadable, a warning (LTP-080). <see cref="Notice"/> is a
/// non-fatal warning about settings that loaded fine but carry an ignored field; it never changes the policy.
/// </summary>
public sealed record PolicyLoad(CommandPolicy Policy, string? Warning = null)
{
    public string? Notice { get; init; }

    /// <summary>
    /// M3-36: the lists were rebuilt from a damaged file (<see cref="FilePolicyStore.ResetField"/>): readable and editable, but
    /// with a <see cref="Warning"/>, so no mode override turns Full auto on until the person changes a list.
    /// </summary>
    public bool ResetAfterDamage { get; init; }
}

/// <summary>
/// Project command settings, written only by the human or by an "always" decision, never by an
/// agent (LTP-080, LTP-041). Read on every approval so a change applies at once (LTP-074 c).
/// </summary>
public interface IPolicyStore
{
    PolicyLoad Load();

    /// <summary>LTP-079: appends <paramref name="pattern"/> to <c>allowed_commands</c>; false when not persisted.</summary>
    bool TryAddAllowed(string pattern);
}

/// <summary>An in-memory store for tests and hosts without a settings file.</summary>
public sealed class InMemoryPolicyStore(CommandPolicy policy) : IPolicyStore
{
    private readonly Lock _gate = new();
    private CommandPolicy _policy = policy;

    public PolicyLoad Load()
    {
        lock (_gate)
        {
            return new(_policy);
        }
    }

    public bool TryAddAllowed(string pattern)
    {
        lock (_gate)
        {
            if (!_policy.Allowed.Contains(pattern, StringComparer.Ordinal))
            {
                _policy = _policy.WithAllowed(pattern);
            }
            return true;
        }
    }
}

/// <summary>
/// JSON settings file: <c>{"mode":"allowlist","allowed_commands":[],"denied_commands":[]}</c>.
/// A legacy <c>test_command</c> field is ignored with a notice (BLUEPRINT principle 9: proof commands belong to the run).
/// Writes follow LTP-079: one process-wide lock, no-link regular file under a size limit,
/// idempotent, temp file created new (0600 on Unix), flushed to disk, original mode restored,
/// then renamed over the target; the temp file is removed on failure. Unknown fields are kept.
/// </summary>
public sealed class FilePolicyStore : IPolicyStore
{
    public const long MaxBytes = 1024 * 1024;

    private static readonly Lock WriteLock = new();
    private readonly string _path;

    public FilePolicyStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public PolicyLoad Load()
    {
        if (!File.Exists(_path) && !Directory.Exists(_path))
        {
            return new(CommandPolicy.Empty);
        }
        var read = ReadObject(out var error);
        if (read is null)
        {
            // LTP-080: invalid settings never enable Full auto; Ask is the conservative fallback.
            return new(CommandPolicy.Empty with { Mode = PermissionMode.Ask }, $"command settings are invalid ({error}); Full auto is off");
        }
        try
        {
            var modeText = read["mode"]?.GetValue<string>()?.ToLowerInvariant();
            PermissionMode? mode = modeText switch
            {
                null or "allowlist" => PermissionMode.Allowlist,
                "ask" => PermissionMode.Ask,
                "full_auto" or "fullauto" => PermissionMode.FullAuto,
                _ => null,
            };
            if (mode is null)
            {
                return new(CommandPolicy.Empty with { Mode = PermissionMode.Ask }, $"command settings have an unknown mode `{modeText}`; Full auto is off");
            }
            if (read[ResetField] is JsonValue reset && reset.TryGetValue<bool>(out var wasReset) && wasReset)
            {
                // M3-36: rebuilt from a damaged file: the lists apply, Full auto stays off (in every mode) until a list is changed.
                return new(new CommandPolicy(Strings(read, "allowed_commands"), Strings(read, "denied_commands"))
                    { Mode = mode == PermissionMode.FullAuto ? PermissionMode.Allowlist : mode.Value },
                    "command settings were rebuilt from a damaged file; Full auto is off until the lists are changed in Settings")
                { ResetAfterDamage = true };
            }
            return new(new CommandPolicy(Strings(read, "allowed_commands"), Strings(read, "denied_commands")) { Mode = mode.Value })
            {
                Notice = read.ContainsKey("test_command")
                    ? "command settings have a `test_command` field, which is ignored: proof commands now belong to each run (e.g. `kodemancer run --proof`)"
                    : null,
            };
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException or JsonException)
        {
            return new(CommandPolicy.Empty with { Mode = PermissionMode.Ask }, $"command settings are invalid ({ex.Message}); Full auto is off");
        }
    }

    public bool TryAddAllowed(string pattern) => TryChange(AllowedField, pattern, add: true);

    /// <summary>The settings field of "Runs without asking" (Settings › Advanced › Commands, M3-15).</summary>
    public const string AllowedField = "allowed_commands";

    /// <summary>The settings field of "Never allowed".</summary>
    public const string DeniedField = "denied_commands";

    /// <summary>M3-36: set when the lists were rebuilt from a damaged file; removed by the person's next change.</summary>
    public const string ResetField = "reset_after_damage";

    /// <summary>
    /// M3-15, the allowlist editor (written by the human only, LTP-080): adds <paramref name="pattern"/> to
    /// <paramref name="field"/> (<see cref="AllowedField"/> or <see cref="DeniedField"/>), or removes every copy of it, with
    /// the same lock, link checks and atomic write as an "always" decision (LTP-079); unknown fields are kept. False when not
    /// persisted, and always false for an unreadable file, which is never written over.
    /// </summary>
    public bool TryChange(string field, string pattern, bool add)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pattern);
        if (field is not (AllowedField or DeniedField))
        {
            throw new ArgumentException("not a command list field", nameof(field));
        }
        lock (WriteLock)
        {
            JsonObject obj;
            if (File.Exists(_path) || Directory.Exists(_path))
            {
                var read = ReadObject(out var error);
                if (read is null)
                {
                    Trace.TraceWarning($"command settings not changed: {error}");
                    return false;
                }
                obj = read;
            }
            else if (!add)
            {
                return true; // nothing to remove
            }
            else if (!SafeParent())
            {
                return false;
            }
            else
            {
                obj = new JsonObject();
            }
            if (obj[field] is not JsonArray list)
            {
                if (obj[field] is not null)
                {
                    return false;
                }
                if (!add)
                {
                    return true;
                }
                list = [];
                obj[field] = list;
            }
            var present = list.Where(n => n is JsonValue v && v.TryGetValue<string>(out var s) && s == pattern).ToList();
            if (add == (present.Count > 0))
            {
                return true;
            }
            if (add)
            {
                list.Add(pattern);
            }
            else
            {
                foreach (var node in present)
                {
                    list.Remove(node);
                }
            }
            obj.Remove(ResetField); // M3-36: the person changed a list, so the rebuilt lists are theirs again
            return WriteAtomically(obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static IEnumerable<string> Strings(JsonObject obj, string name) =>
        obj[name] is JsonArray a ? a.Select(n => n?.GetValue<string>() ?? throw new FormatException($"`{name}` has a null entry")) : [];

    private JsonObject? ReadObject(out string? error)
    {
        error = null;
        try
        {
            var info = new FileInfo(_path);
            if (!SafeParent() || info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                || info.Attributes.HasFlag(FileAttributes.Directory))
            {
                error = "the settings file is a link, a directory or under a link";
                return null;
            }
            if (info.Length > MaxBytes)
            {
                error = "the settings file is too large";
                return null;
            }
            if (JsonNode.Parse(File.ReadAllText(_path)) is JsonObject obj)
            {
                return obj;
            }
            error = "the settings file is not a JSON object";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>No component of the parent path is a link or reparse point. Never throws: an unreadable component is unsafe (LTP-079).</summary>
    private bool SafeParent()
    {
        try
        {
            for (var dir = new DirectoryInfo(Path.GetDirectoryName(_path)!); dir is not null; dir = dir.Parent)
            {
                if (!dir.Exists || dir.LinkTarget is not null || (dir.Parent is not null && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)))
                {
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        {
            Trace.TraceWarning($"settings folder could not be checked: {ex.Message}");
            return false;
        }
    }

    private bool WriteAtomically(string content)
    {
        var dir = Path.GetDirectoryName(_path)!;
        var temp = Path.Combine(dir, "." + Path.GetFileName(_path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        var exists = File.Exists(_path);
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var fs = new FileStream(temp, options))
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(content);
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
            }
            if (exists && !OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(temp, File.GetUnixFileMode(_path));
            }
            Replace(temp, exists);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"always-allow not persisted: {ex.Message}");
            TryDelete(temp);
            return false;
        }
    }

    private void Replace(string temp, bool exists)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (exists && OperatingSystem.IsWindows())
                {
                    // LTP-079 Windows note: File.Replace keeps the original ACL.
                    File.Replace(temp, _path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temp, _path, overwrite: true);
                }
                return;
            }
            catch (IOException) when (OperatingSystem.IsWindows() && attempt < 3)
            {
                // Sharing violations from antivirus or editors are brief.
                Thread.Sleep(50);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"temp settings file `{path}` was not removed: {ex.Message}");
        }
    }
}

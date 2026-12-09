using System.Diagnostics;
using System.Globalization;
using System.Text;
using Kodemancer.Core.Tools;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Agents.Spill;

/// <summary>Stores the full text of cut tool outputs for one session (LTP-033).</summary>
public interface IOutputSpillStore : IDisposable
{
    /// <summary>Stores <paramref name="text"/>; returns its workspace-relative path for read_file, or null when not stored.</summary>
    string? Store(string text);
}

/// <summary>
/// LTP-033 file store: <c>&lt;root&gt;/.kodemancer-outputs/&lt;session&gt;/&lt;n&gt;.txt</c>. The session folder
/// keeps ASCII letters, digits and <c>_</c> (anything else becomes <c>-</c>), at most 80 chars, falls back
/// to <c>session</c> and takes <c>-2</c>..<c>-1000</c> when taken. Folders are owner-only on Unix (0700,
/// files 0600, create-new); any link in the path is refused and the canonical path must stay under the
/// canonical root. A <c>.gitignore</c> with <c>*</c> keeps it out of version control. Caps: 50 MB per
/// file, 500 MB per session; above them, or after the first folder failure, nothing more is stored.
/// Dispose deletes the session folder unless the root is a linked worktree (<c>.git</c> is a file).
/// </summary>
public sealed class FileOutputSpillStore : IOutputSpillStore
{
    public const long MaxFileBytes = 50L * 1000 * 1000;
    public const long MaxSessionBytes = 500L * 1000 * 1000;
    public const int MaxNameChars = 80;

    private readonly string _root;
    private readonly string _sessionName;
    private readonly Lock _gate = new();
    private string? _dir;
    private bool _failed;
    private long _bytes;
    private int _count;

    /// <param name="root">Canonical workspace root (e.g. <see cref="PathSandbox.Root"/>).</param>
    /// <param name="sessionId">Session id; sanitized into the folder name.</param>
    public FileOutputSpillStore(string root, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
        _sessionName = SanitizeName(sessionId);
    }

    /// <summary>The session folder once created (absolute), for tests and cleanup.</summary>
    public string? Directory => _dir;

    public string? Store(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        lock (_gate)
        {
            if (_failed || bytes.Length > MaxFileBytes || _bytes + bytes.Length > MaxSessionBytes)
            {
                return null;
            }
            if (_dir is null && !TryCreateDir())
            {
                _failed = true; // LTP-033: after the first folder failure, stop trying for this session
                return null;
            }
            var name = (++_count).ToString(CultureInfo.InvariantCulture) + ".txt";
            var full = Path.Combine(_dir!, name);
            try
            {
                using var stream = new FileStream(full, CreateOptions(FileMode.CreateNew));
                stream.Write(bytes);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"spill: could not store output {name}: {e.Message}");
                return null;
            }
            _bytes += bytes.Length;
            return Path.GetRelativePath(_root, full).Replace('\\', '/');
        }
    }

    public void Dispose()
    {
        string? dir;
        lock (_gate)
        {
            dir = _dir;
            _dir = null;
            _failed = true;
        }
        if (dir is null || File.Exists(Path.Combine(_root, ".git")))
        {
            return; // nothing stored, or a linked worktree: the folder leaves with the worktree
        }
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                System.IO.Directory.Delete(dir, recursive: true);
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Windows note: a scanner can hold a file briefly; retry, then leave it (it is git-ignored).
                if (attempt == 5)
                {
                    Trace.TraceWarning($"spill: session folder `{dir}` was not removed: {e.Message}");
                    return;
                }
                Thread.Sleep(100 * attempt);
            }
        }
    }

    /// <summary>LTP-033 session folder name.</summary>
    public static string SanitizeName(string? sessionId)
    {
        var chars = (sessionId ?? "").Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '-').Take(MaxNameChars).ToArray();
        var name = new string(chars);
        return name.Trim('-').Length == 0 ? "session" : name;
    }

    private bool TryCreateDir()
    {
        try
        {
            var outputs = Path.Combine(_root, OutputCap.SpillDirectoryName);
            if (!EnsureDirectory(outputs))
            {
                return false;
            }
            var ignore = Path.Combine(outputs, ".gitignore");
            if (FileKind.Of(ignore) == EntryKind.Missing)
            {
                using var stream = new FileStream(ignore, CreateOptions(FileMode.CreateNew));
                stream.Write("*\n"u8);
            }
            for (var n = 1; n <= 1000; n++)
            {
                var candidate = Path.Combine(outputs, n == 1 ? _sessionName : $"{_sessionName}-{n.ToString(CultureInfo.InvariantCulture)}");
                if (FileKind.Of(candidate) != EntryKind.Missing)
                {
                    continue;
                }
                if (!EnsureDirectory(candidate))
                {
                    return false;
                }
                _dir = candidate;
                return true;
            }
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"spill: output folder unavailable: {e.Message}");
            return false;
        }
    }

    /// <summary>Creates (owner-only on Unix) or accepts a real directory that is no link and stays under the root.</summary>
    private bool EnsureDirectory(string path)
    {
        var kind = FileKind.Of(path);
        if (kind == EntryKind.Missing)
        {
            if (OperatingSystem.IsWindows())
            {
                System.IO.Directory.CreateDirectory(path);
            }
            else
            {
                System.IO.Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            kind = FileKind.Of(path);
        }
        if (kind != EntryKind.Directory)
        {
            return false; // a link, junction or file in the way is refused
        }
        var real = PathSandbox.Canonicalize(path);
        return real.TryGetValue(out var canonical) && PathRules.IsUnder(_root, canonical, PathSandbox.IgnoreCase)
            && !string.Equals(canonical, _root, PathSandbox.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static FileStreamOptions CreateOptions(FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.Read };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }
        return options;
    }
}

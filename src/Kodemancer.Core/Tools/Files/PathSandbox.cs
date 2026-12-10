using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Files;

/// <summary>A path checked against the sandbox.</summary>
/// <param name="Relative"><c>/</c>-joined path relative to the root, as the model wrote it.</param>
/// <param name="Physical">Canonical parent plus the final name, not following a final link.</param>
/// <param name="Real">Fully canonical path, every link followed.</param>
public sealed record ResolvedPath(string Relative, string Physical, string Real)
{
    /// <summary>
    /// Set by <see cref="PathSandbox.ResolveForWrite"/>: the protected entry (<c>.vscode</c>, <c>.github/workflows</c>, ...)
    /// the written spelling or the real target falls under. Writes there ask the human once (M1-20).
    /// </summary>
    public string? Protected { get; init; }
}

/// <summary>
/// Confines paths to a workspace root (LTP-040, LTP-041, DLV-089): lexical rules first, then the
/// real path, with every link (symlink, junction) followed, must stay under the canonical root.
/// </summary>
public sealed class PathSandbox
{
    private const int MaxLinkHops = 40;

    public PathSandbox(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        var real = Canonicalize(Path.GetFullPath(root));
        Root = real.IsSuccess ? real.Value : throw new ArgumentException(real.Error, nameof(root));
    }

    /// <summary>Canonical workspace root.</summary>
    public string Root { get; }

    /// <summary>NTFS (and the default macOS volume) compare names case-insensitively (DLV-089).</summary>
    public static bool IgnoreCase => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    public static StringComparer PathComparer => IgnoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public Result<ResolvedPath, string> Resolve(string? raw)
    {
        var normalized = PathRules.Normalize(raw, OperatingSystem.IsWindows());
        if (!normalized.TryGetValue(out var rel))
        {
            return normalized.Error;
        }
        var lexical = rel == "." ? Root : Path.Combine(Root, rel.Replace('/', Path.DirectorySeparatorChar));
        var real = Canonicalize(lexical);
        if (!real.TryGetValue(out var realPath))
        {
            return real.Error;
        }
        if (!PathRules.IsUnder(Root, realPath, IgnoreCase))
        {
            return $"`{raw}` resolves outside the workspace";
        }
        var physical = Root;
        if (rel != ".")
        {
            var parent = Canonicalize(Path.GetDirectoryName(lexical) ?? Root);
            if (!parent.TryGetValue(out var parentPath) || !PathRules.IsUnder(Root, parentPath, IgnoreCase))
            {
                return $"`{raw}` resolves outside the workspace";
            }
            physical = Path.Combine(parentPath, Path.GetFileName(lexical));
        }
        return new ResolvedPath(rel, physical, realPath);
    }

    /// <summary>
    /// Resolves a write target: on top of <see cref="Resolve"/>, refuses <c>.git</c> on the lexical and
    /// real path and a target that is itself a link (LTP-041).
    /// </summary>
    public Result<ResolvedPath, string> ResolveForWrite(string? raw)
    {
        var resolved = Resolve(raw);
        if (!resolved.TryGetValue(out var p))
        {
            return resolved;
        }
        var realRel = Path.GetRelativePath(Root, p.Real);
        string? alias = null;
        if (OperatingSystem.IsWindows())
        {
            // LTP-040/041 Windows notes: `GIT~1` aliases `.git`, so check the long names.
            try
            {
                var expanded = ShortNames.Expand(Root, realRel, ShortNames.WindowsLongPath);
                realRel = expanded.LongRelative;
                alias = expanded.Alias;
            }
            catch (IOException ex)
            {
                return $"`{p.Relative}` could not be checked: {ex.Message}";
            }
        }
        if (PathRules.HasGitComponent(p.Relative) || PathRules.HasGitComponent(realRel))
        {
            return $"`{p.Relative}` is inside .git; writing there is not allowed";
        }
        if (alias is not null)
        {
            return $"`{p.Relative}` uses the 8.3 short name `{alias}`; use the long name instead";
        }
        if (FileKind.Of(p.Physical) == EntryKind.Link)
        {
            return $"`{p.Relative}` is a symbolic link; write to its target path instead";
        }
        return p with { Protected = ProtectedEntry(p.Relative, realRel) };
    }

    /// <summary>
    /// M1-20: the protected entry of the written spelling or the real (long-name) target, through the one list in
    /// <see cref="Permissions.PathFacts"/> (LTP-041, LTP-082). 8.3 aliases are matched on every OS: asking more is safe.
    /// </summary>
    private static string? ProtectedEntry(string relative, string realRelative)
    {
        static List<string> Split(string path) =>
            path.Split('/', '\\').Where(s => s.Length > 0 && s != ".").ToList();
        return Permissions.PathFacts.ProtectedEntry(Split(relative), windows: true)
            ?? Permissions.PathFacts.ProtectedEntry(Split(realRelative), windows: true);
    }

    /// <summary>Relative <c>/</c>-joined form of a real path under the root.</summary>
    public string ToRelative(string real) => Path.GetRelativePath(Root, real).Replace('\\', '/');

    /// <summary>
    /// Follows every link component by component; components that do not exist yet are appended
    /// as they are (LTP-040: canonicalize the nearest existing ancestor).
    /// </summary>
    internal static Result<string, string> Canonicalize(string full)
    {
        var pending = new Stack<string>();
        PushComponents(full, pending, out var current);
        var hops = 0;
        while (pending.Count > 0)
        {
            var c = pending.Pop();
            if (c == ".")
            {
                continue;
            }
            if (c == "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }
            var next = Path.Combine(current, c);
            var target = FileKind.LinkTarget(next);
            if (target is null)
            {
                current = next;
                continue;
            }
            if (++hops > MaxLinkHops)
            {
                return Result.Fail<string, string>("too many levels of symbolic links");
            }
            var absolute = Path.IsPathRooted(target) ? target : Path.Combine(current, target);
            PushComponents(Path.GetFullPath(absolute), pending, out current);
        }
        return Result.Ok<string, string>(current);
    }

    private static void PushComponents(string full, Stack<string> pending, out string root)
    {
        root = Path.GetPathRoot(full) ?? string.Empty;
        var parts = full[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var i = parts.Length - 1; i >= 0; i--)
        {
            pending.Push(parts[i]);
        }
    }
}

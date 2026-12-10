using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Permissions.Shell;

/// <summary>Where a path argument or redirect target lands.</summary>
public enum Placement
{
    /// <summary>Inside the workspace and not protected.</summary>
    Inside,

    /// <summary>Outside the workspace, or it cannot be placed (<c>~</c>, UNC, device, provider path, wildcard write...): once-only ask.</summary>
    Unplaced,

    /// <summary>A write under a protected path (<c>.vscode</c>, <c>.github/workflows</c>...): once-only ask (M1-20).</summary>
    Protected,

    /// <summary>A write inside <c>.git</c>: refused (LTP-041).</summary>
    Git,
}

/// <summary>The placement of one path with the model-facing reason.</summary>
public sealed record PathCheck(Placement Placement, string? Reason)
{
    public static PathCheck Ok { get; } = new(Placement.Inside, null);
}

/// <summary>
/// Path checks of the composite gate (M1-18b). Paths are relative to the command's working directory; they are joined
/// to it and collapsed lexically, then the real path (links followed) must stay under the root, as for
/// <c>read_file</c> (LTP-040). Writes also go through the write sandbox: <c>.git</c> is refused and protected paths ask
/// once (LTP-041, M1-20). <c>~</c>, UNC and device paths and provider-qualified paths (<c>env:</c>, <c>HKLM:</c>,
/// <c>Registry::</c>) cannot be placed. A wildcard read is checked on its static directory prefix; a wildcard write
/// cannot be placed (its targets are unknown).
/// </summary>
public static class ShellPaths
{
    private static readonly char[] Wildcards = ['*', '?', '['];

    /// <param name="value">The path as written (constant).</param>
    /// <param name="literal">From a <c>-LiteralPath</c> parameter or a redirect: no wildcard expansion.</param>
    /// <param name="root">Canonical workspace root.</param>
    /// <param name="workingDirectory">Working directory relative to the root (<c>.</c> for the root).</param>
    public static PathCheck Read(string value, bool literal, string root, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (Unplaceable(value) is { } why)
        {
            return new(Placement.Unplaced, why);
        }
        if (!literal && ClimbsAfterWildcard(value) is { } climb)
        {
            return new(Placement.Unplaced, climb);
        }
        var path = literal ? value : StaticPrefix(value);
        var full = Join(root, workingDirectory, path);
        if (full is null || !PathRules.IsUnder(root, full, PathSandbox.IgnoreCase))
        {
            return new(Placement.Unplaced, $"`{value}` is outside the workspace");
        }
        var real = PathSandbox.Canonicalize(full);
        return real.TryGetValue(out var realPath) && PathRules.IsUnder(root, realPath, PathSandbox.IgnoreCase)
            ? PathCheck.Ok
            : new(Placement.Unplaced, $"`{value}` resolves outside the workspace");
    }

    /// <summary>A write target: read placement, then <c>.git</c> (refused), the root itself, protected entries and the write sandbox.</summary>
    public static PathCheck Write(string value, bool literal, string root, string workingDirectory)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (Unplaceable(value) is { } why)
        {
            return new(Placement.Unplaced, why);
        }
        var wildcard = !literal && value.IndexOfAny(Wildcards) >= 0;
        if (wildcard)
        {
            // Review F-01: a wildcard's targets are unknown, so every written segment is checked, not only the prefix.
            var written = Segments(value);
            if (written.Any(PathRules.HasGitComponent) || PathFacts.ProtectedEntry(written, windows: true) == ".git")
            {
                return new(Placement.Git, $"`{value}` reaches into .git; writing there is not allowed (LTP-041)");
            }
            if (ClimbsAfterWildcard(value) is { } climb)
            {
                return new(Placement.Unplaced, climb);
            }
        }
        var full = Join(root, workingDirectory, wildcard ? StaticPrefix(value) : value);
        if (full is null || !PathRules.IsUnder(root, full, PathSandbox.IgnoreCase))
        {
            return new(Placement.Unplaced, $"`{value}` is outside the workspace");
        }
        var real = PathSandbox.Canonicalize(full);
        if (!real.TryGetValue(out var realPath) || !PathRules.IsUnder(root, realPath, PathSandbox.IgnoreCase))
        {
            return new(Placement.Unplaced, $"`{value}` resolves outside the workspace");
        }
        var rel = Relative(root, full);
        var realRel = Relative(root, realPath);
        // LTP-041: `.git` in the written spelling, the real target or an 8.3 alias of it is refused.
        if (PathRules.HasGitComponent(rel) || PathRules.HasGitComponent(realRel)
            || PathFacts.ProtectedEntry(Segments(rel), windows: true) == ".git" || PathFacts.ProtectedEntry(Segments(realRel), windows: true) == ".git")
        {
            return new(Placement.Git, $"`{value}` is inside .git; writing there is not allowed (LTP-041)");
        }
        if (rel == "." || realRel == ".")
        {
            return new(Placement.Unplaced, $"`{value}` is the whole workspace, including .git");
        }
        if ((PathFacts.ProtectedEntry(Segments(rel), windows: true) ?? PathFacts.ProtectedEntry(Segments(realRel), windows: true)) is { } entry)
        {
            return new(Placement.Protected, $"`{value}` is under the protected path {entry} (M1-20)");
        }
        if (wildcard && PathFacts.ProtectedEntry(Segments(value), windows: true) is { } wildEntry)
        {
            return new(Placement.Protected, $"`{value}` reaches the protected path {wildEntry} (M1-20)");
        }
        if (wildcard)
        {
            return new(Placement.Unplaced, $"`{value}` is a wildcard; the files it writes cannot be known before it runs");
        }
        var checkedWrite = new PathSandbox(root).ResolveForWrite(rel);
        if (!checkedWrite.TryGetValue(out var resolved))
        {
            return new(Placement.Unplaced, checkedWrite.Error);
        }
        return resolved.Protected is { } protectedEntry
            ? new(Placement.Protected, $"`{value}` is under the protected path {protectedEntry} (M1-20)")
            : PathCheck.Ok;
    }

    /// <summary>
    /// Why a path cannot be placed in the workspace, or null: home (<c>~</c>), UNC and device paths (<c>\\server</c>,
    /// <c>\\?\</c>), provider-qualified paths (<c>env:</c>, <c>HKLM:</c>, <c>Registry::</c>), drive-relative <c>C:x</c>,
    /// <c>%VAR%</c> references and empty text.
    /// </summary>
    public static string? Unplaceable(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length == 0)
        {
            return "an empty path cannot be placed";
        }
        if (value[0] == '~')
        {
            return $"`{value}` refers to a home directory, which is outside the workspace";
        }
        if (value.StartsWith(@"\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal)
            || value.StartsWith(@"\/", StringComparison.Ordinal) || value.StartsWith(@"/\", StringComparison.Ordinal))
        {
            return $"`{value}` is a network or device path, which is outside the workspace";
        }
        if (value.Contains("::", StringComparison.Ordinal))
        {
            return $"`{value}` is a provider-qualified path, which cannot be placed in the workspace";
        }
        var colon = value.IndexOf(':', StringComparison.Ordinal);
        if (colon > 1)
        {
            return $"`{value}` names a PowerShell drive (`{value[..colon]}:`), which cannot be placed in the workspace";
        }
        if (colon == 1 && (value.Length == 2 || value[2] is not ('\\' or '/')))
        {
            return $"`{value}` is relative to a drive's current directory; use a path inside the workspace";
        }
        return Tools.Commands.ArgumentRules.HasWindowsVariable(value)
            ? $"`{value}` uses an environment variable reference, which cannot be placed in the workspace"
            : null;
    }

    /// <summary>The directory part before the first segment holding a wildcard (<c>src/*.cs</c> is <c>src</c>, <c>*</c> is <c>.</c>).</summary>
    public static string StaticPrefix(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var cut = value.IndexOfAny(Wildcards);
        if (cut < 0)
        {
            return value;
        }
        var sep = value.LastIndexOfAny(['/', '\\'], cut);
        return sep < 0 ? "." : sep == 0 ? value[..1] : value[..sep];
    }

    /// <summary>
    /// Review F-01: PowerShell expands the wildcard first and applies a later <c>..</c> to each match, so
    /// <c>s*/../../x</c> can leave the static prefix; such a path cannot be placed before it runs.
    /// </summary>
    private static string? ClimbsAfterWildcard(string value)
    {
        var segments = value.Split('/', '\\');
        var first = Array.FindIndex(segments, seg => seg.IndexOfAny(Wildcards) >= 0);
        return first >= 0 && segments.Skip(first + 1).Any(seg => seg.Trim().TrimEnd('.').Length == 0 && seg.Contains("..", StringComparison.Ordinal))
            ? $"`{value}` climbs with `..` after a wildcard; the paths it reaches cannot be known before it runs"
            : null;
    }

    /// <summary>Absolute lexical path: the value joined to the working directory, <c>..</c> collapsed; null when unusable.</summary>
    private static string? Join(string root, string workingDirectory, string value)
    {
        // Windows is the product; on other OSes `\` is still read as a separator (fail-closed for `a\..\..\x`).
        var v = OperatingSystem.IsWindows() ? value : value.Replace('\\', '/');
        var cwd = OperatingSystem.IsWindows() ? workingDirectory : workingDirectory.Replace('\\', '/');
        if (!OperatingSystem.IsWindows() && v.Length >= 2 && char.IsAsciiLetter(v[0]) && v[1] == ':')
        {
            // A drive path cannot name anything under a POSIX root.
            return null;
        }
        try
        {
            return Path.GetFullPath(Path.IsPathRooted(v) ? v : Path.Combine(root, cwd, v));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static string Relative(string root, string full) => Path.GetRelativePath(root, full).Replace('\\', '/');

    private static List<string> Segments(string rel) => rel.Split('/', '\\').Where(s => s.Length > 0 && s != ".").ToList();
}

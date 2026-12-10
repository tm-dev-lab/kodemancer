using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// M1-18c (carried from the M1-18b review): <c>run_command</c> never runs inside <c>.git</c>. A command there acts on
/// repository internals through relative paths no part check can place (LTP-041 fixed exclusion). Checked on the path
/// as written, on the real path (links followed) and, on Windows, on long names (<c>GIT~1</c> is <c>.git</c>), the same
/// as <see cref="PathSandbox.ResolveForWrite"/>. A structural refusal, not a denial.
/// </summary>
public static class WorkingDirectoryRules
{
    /// <summary>Null when the directory may be used; otherwise the model-facing refusal.</summary>
    public static string? Check(string root, ResolvedPath cwd, Func<string, string?>? longPathOf = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(cwd);
        var realRel = Path.GetRelativePath(root, cwd.Real);
        if (longPathOf is null && OperatingSystem.IsWindows())
        {
            longPathOf = ShortNames.WindowsLongPath;
        }
        if (longPathOf is not null)
        {
            try
            {
                realRel = ShortNames.Expand(root, realRel, longPathOf).LongRelative;
            }
            catch (IOException ex)
            {
                return $"cwd `{cwd.Relative}` could not be checked: {ex.Message}";
            }
        }
        return PathRules.HasGitComponent(cwd.Relative) || PathRules.HasGitComponent(realRel)
            ? $"cwd `{cwd.Relative}` is inside .git; commands never run there (run git from the workspace root instead)"
            : null;
    }
}

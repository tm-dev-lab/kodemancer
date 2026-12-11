using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Delivery.Executor;

/// <summary>
/// M2-07 scope write gate: a write is allowed only when the written path and its real target both match a task
/// <c>scope</c> glob (LTP-041, LTP-042). M3-24 (2): in Autonomous mode (<paramref name="acceptOutside"/>) a write outside the
/// scope goes ahead; the runner lists those files and they integrate only if the reviewer approves. Globs are anchored at the worktree root: a glob without <c>/</c> names a
/// root entry, never "that file name anywhere" (the search tool's reading would widen the boundary). The app's
/// <c>.kodemancer/</c> folder is refused in every scope (DLV-024). Refusals point to <c>needs_scope</c> (Q9). M3-34: the exact
/// paths the person allowed for the task (<paramref name="granted"/>, <see cref="ScopeGrants"/>) are in scope too, matched as
/// whole paths, never as globs; both the written path and its real target must still pass, so a granted link to elsewhere is refused.
/// </summary>
public sealed class ScopeWriteGate(IReadOnlyList<string> scope, bool acceptOutside = false, IReadOnlyList<string>? granted = null) : IWriteGate
{
    private readonly IReadOnlyList<string> _granted = granted ?? [];

    public ValueTask<WriteGateDecision> CheckWriteAsync(WriteGateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        string[] paths = [request.RelativePath, request.RealRelativePath ?? request.RelativePath];
        if (paths.Any(IsAppFolder))
        {
            return ValueTask.FromResult(WriteGateDecision.Deny(
                $"`{request.RelativePath}` is under {DeliveryPaths.FolderName}/, which only the app writes (DLV-024)."));
        }
        if (acceptOutside || paths.All(InScope))
        {
            return ValueTask.FromResult(WriteGateDecision.Allow);
        }
        var globs = scope.Count == 0 ? "none" : string.Join(", ", scope.Select(g => $"`{g}`"));
        if (_granted.Count > 0)
            globs += "; allowed by the person: " + string.Join(", ", _granted.Select(g => $"`{g}`"));
        return ValueTask.FromResult(WriteGateDecision.Deny(
            $"`{request.RelativePath}` is outside the task scope ({globs}). If the task needs it, finish with submit_result "
            + "and needs_scope: the paths and why."));
    }

    public bool InScope(string relativePath) =>
        scope.Any(g => !string.IsNullOrWhiteSpace(g) && Glob.IsMatch("/" + g.Trim().TrimStart('/', '\\'), relativePath, PathSandbox.IgnoreCase))
        || IsGranted(relativePath);

    /// <summary>M3-34: the path is one the person allowed for the task, compared whole (never a pattern).</summary>
    public bool IsGranted(string relativePath)
    {
        var path = relativePath.Replace('\\', '/').Trim('/');
        return _granted.Any(g => string.Equals(g, path, PathSandbox.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
    }

    private static bool IsAppFolder(string relativePath) =>
        relativePath.Split('/', '\\').FirstOrDefault(s => s.Length > 0 && s != ".") is { } first
        && first.Equals(DeliveryPaths.FolderName, StringComparison.OrdinalIgnoreCase);
}

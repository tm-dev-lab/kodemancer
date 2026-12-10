namespace Kodemancer.Core.Tools.Files;

/// <summary>Shared target checks for file tools (LTP-043).</summary>
internal static class FileChecks
{
    /// <summary>Null when <paramref name="p"/> is an existing regular file; otherwise the refusal.</summary>
    public static string? RequireRegular(ResolvedPath p) => FileKind.Of(p.Real) switch
    {
        EntryKind.Regular => null,
        EntryKind.Missing => $"file not found: `{p.Relative}`",
        EntryKind.Directory => $"`{p.Relative}` is a directory; use list_dir",
        _ => $"`{p.Relative}` is not a regular file",
    };

    /// <summary>Null when the write target is missing or a regular file; otherwise the refusal (LTP-043).</summary>
    public static string? RequireWritable(ResolvedPath p) => FileKind.Of(p.Real) switch
    {
        EntryKind.Regular or EntryKind.Missing => null,
        EntryKind.Directory => $"`{p.Relative}` is a directory; give a file path",
        _ => $"`{p.Relative}` exists but is not a regular file",
    };

    /// <summary>
    /// M2-07: every write is checked against <see cref="ToolContext.ScopeGate"/> on the written and the real path (LTP-041).
    /// A refusal is a plain error, not an LTP-018 denial: the model is told to ask for scope, not stopped.
    /// </summary>
    public static async Task<ToolOutput?> CheckScopeAsync(ToolContext ctx, string tool, ResolvedPath p, CancellationToken ct)
    {
        if (ctx.ScopeGate is not { } gate)
        {
            return null;
        }
        var request = new WriteGateRequest(tool, p.Relative, "task scope") { RealRelativePath = ctx.Sandbox.ToRelative(p.Real) };
        var decision = await gate.CheckWriteAsync(request, ct).ConfigureAwait(false);
        return decision.Allowed ? null : ToolOutput.Error(decision.Reason ?? "the path is outside the task scope");
    }

    /// <summary>
    /// M1-20: a write under a protected path asks the human once through <see cref="ToolContext.WriteGate"/>.
    /// Null when the write may go ahead; otherwise the denial, flagged for LTP-018.
    /// </summary>
    public static async Task<ToolOutput?> AskIfProtectedAsync(ToolContext ctx, string tool, ResolvedPath p, CancellationToken ct)
    {
        if (p.Protected is not { } entry)
        {
            return null;
        }
        var decision = await ctx.WriteGate.CheckWriteAsync(new WriteGateRequest(tool, p.Relative, $"protected path: {entry}"), ct)
            .ConfigureAwait(false);
        return decision.Allowed ? null : ToolOutput.Denied(decision.Reason ?? "file change denied");
    }
}

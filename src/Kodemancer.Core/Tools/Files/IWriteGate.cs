namespace Kodemancer.Core.Tools.Files;

/// <summary>A file change under a protected path, waiting for the human (M1-20).</summary>
/// <param name="Tool">The tool that writes (<c>write_file</c>, <c>str_replace</c>, <c>apply_patch</c>).</param>
/// <param name="RelativePath">The path as the model wrote it, relative to the workspace root.</param>
/// <param name="Reason">Why the human is asked, e.g. <c>protected path: .github/workflows</c>.</param>
public sealed record WriteGateRequest(string Tool, string RelativePath, string Reason)
{
    /// <summary>The real target (every link followed), relative to the root: scope is checked on both paths (LTP-041).</summary>
    public string? RealRelativePath { get; init; }
}

/// <summary>Allow, or deny with the model-facing text. A denial counts for LTP-018.</summary>
public sealed record WriteGateDecision(bool Allowed, string? Reason)
{
    public static WriteGateDecision Allow { get; } = new(true, null);

    public static WriteGateDecision Deny(string reason) => new(false, reason);
}

/// <summary>
/// M1-20 seam: file tools ask here before changing a protected path (<c>.kodemancer</c>, <c>.vscode</c>, <c>.husky</c>,
/// <c>.gitmodules</c>, <c>.github/workflows</c>). Once-only: no "always", no run grant, no Full auto, no judge.
/// </summary>
public interface IWriteGate
{
    ValueTask<WriteGateDecision> CheckWriteAsync(WriteGateRequest request, CancellationToken ct);
}

/// <summary>No human to ask (eval harness, tests): every protected write is denied.</summary>
public sealed class NoHumanWriteGate : IWriteGate
{
    public const string Message = "File change denied: the path is protected and no human is available to approve it.";

    public static NoHumanWriteGate Instance { get; } = new();

    public ValueTask<WriteGateDecision> CheckWriteAsync(WriteGateRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ValueTask.FromResult(WriteGateDecision.Deny($"{Message} ({request.Reason})"));
    }
}

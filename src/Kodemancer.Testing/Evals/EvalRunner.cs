using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kodemancer.Core.Models;

namespace Kodemancer.Testing.Evals;

public enum EvalStatus
{
    Passed,
    Failed,
    Skipped,
}

/// <summary>Scored result of one scenario. <see cref="Score"/> is the fraction of checks that passed.</summary>
public sealed record EvalResult(
    string Id,
    EvalStatus Status,
    IReadOnlyList<CheckResult> Checks,
    int Steps,
    Usage Usage,
    long DurationMs,
    string? RunError)
{
    /// <summary>Set when the temp workspace could not be deleted after the run; the outcome stands.</summary>
    public string? CleanupError { get; init; }

    public double Score => Checks.Count == 0 ? 0 : (double)Checks.Count(c => c.Passed) / Checks.Count;
}

/// <summary>Results of a set of scenarios, serializable as the JSON report.</summary>
public sealed record EvalReport(IReadOnlyList<EvalResult> Results)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public int Passed => Results.Count(r => r.Status == EvalStatus.Passed);

    public int Failed => Results.Count(r => r.Status == EvalStatus.Failed);

    public int Skipped => Results.Count(r => r.Status == EvalStatus.Skipped);

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);
}

/// <summary>
/// Runs scenarios, each in its own temp workspace under <c>TMPDIR</c> (set by scripts/test.sh),
/// deleted after the scenario whatever the outcome. <paramref name="commandTimeout"/> overrides
/// <see cref="CheckEvaluator.CommandTimeout"/> for <c>command_exits_zero</c> checks; <paramref name="commandClock"/> measures that
/// limit (M3-40: tests pass a manual clock).
/// </summary>
public sealed class EvalRunner(IAgentRunner agent, string? tempRoot = null, TimeSpan? commandTimeout = null, TimeProvider? commandClock = null)
{
    /// <summary><see cref="Path.GetTempPath"/> honors <c>TMPDIR</c> on Unix.</summary>
    public static string DefaultTempRoot => Path.Combine(Path.GetTempPath(), "kodemancer-evals");

    /// <summary>Attempts to delete a workspace before giving up (a just-killed process may still hold files).</summary>
    public const int DeleteAttempts = 5;

    private static readonly TimeSpan DeleteRetryDelay = TimeSpan.FromMilliseconds(200);

    private readonly string _tempRoot = tempRoot ?? DefaultTempRoot;

    public async Task<EvalReport> RunAllAsync(IEnumerable<EvalScenario> scenarios, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scenarios);
        var results = new List<EvalResult>();
        foreach (var scenario in scenarios)
        {
            results.Add(await RunAsync(scenario, cancellationToken).ConfigureAwait(false));
        }
        return new EvalReport(results);
    }

    public async Task<EvalResult> RunAsync(EvalScenario scenario, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(agent);
        if (scenario.Requires.Any(r => !agent.Capabilities.Contains(r)) || scenario.MissingTools.Count > 0)
        {
            return new EvalResult(scenario.Id, EvalStatus.Skipped, [], 0, Usage.Zero, 0, null);
        }
        var clock = Stopwatch.StartNew();
        var workspace = Path.Combine(_tempRoot, "run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        EvalResult result;
        string? cleanupError;
        try
        {
            result = await RunInWorkspaceAsync(scenario, workspace, clock, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Never throws: a cleanup failure must not replace the outcome or the cancellation.
            cleanupError = await TryDeleteWorkspaceAsync(workspace).ConfigureAwait(false);
            if (cleanupError is not null)
            {
                Trace.TraceWarning($"eval {scenario.Id}: {cleanupError}");
            }
        }
        return result with { CleanupError = cleanupError };
    }

    private async Task<EvalResult> RunInWorkspaceAsync(
        EvalScenario scenario, string workspace, Stopwatch clock, CancellationToken cancellationToken)
    {
        Seed(workspace, scenario.SeedFiles);
        var run = await agent.RunAsync(scenario.Prompt, workspace, scenario.CreateBackend(), scenario.Proof, cancellationToken)
            .ConfigureAwait(false);
        var checks = new List<CheckResult>();
        foreach (var check in scenario.Checks)
        {
            checks.Add(await CheckEvaluator.EvaluateAsync(check, workspace, cancellationToken, commandTimeout, commandClock)
                .ConfigureAwait(false));
        }
        var passed = run.Error is null && checks.Count > 0 && checks.All(c => c.Passed);
        return new EvalResult(scenario.Id, passed ? EvalStatus.Passed : EvalStatus.Failed, checks,
            run.Steps, run.Usage, clock.ElapsedMilliseconds, run.Error);
    }

    /// <summary>
    /// Deletes the workspace, retrying briefly (Windows keeps files locked for a moment after a kill).
    /// Returns the last error instead of throwing.
    /// </summary>
    private static async Task<string?> TryDeleteWorkspaceAsync(string workspace)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(workspace))
                {
                    Directory.Delete(workspace, recursive: true);
                }
                return null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt >= DeleteAttempts)
                {
                    return $"workspace not deleted: {workspace}: {e.Message}";
                }
            }
            await Task.Delay(DeleteRetryDelay, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static void Seed(string workspace, IReadOnlyDictionary<string, string> files)
    {
        foreach (var (path, content) in files)
        {
            if (!ScriptedWriteRunner.TryResolve(workspace, path, out var full))
            {
                throw new InvalidOperationException($"seed path outside workspace: {path}");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
    }
}

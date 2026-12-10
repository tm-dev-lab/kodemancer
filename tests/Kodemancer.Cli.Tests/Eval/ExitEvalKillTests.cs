using System.Diagnostics;
using System.Globalization;
using Xunit.Abstractions;

namespace Kodemancer.Cli.Tests.Eval;

/// <summary>
/// M2-14 (b): the test host process runs <c>deliver</c> and is killed with its whole process tree at seeded random times
/// (within the measured length of an uninterrupted run), then started again until the spec completes. The end state must
/// equal the uninterrupted run's. Set <c>KODEMANCER_EVAL_SEED</c> to replay a seed (timing still varies).
/// </summary>
[Collection(ExitEvalGroup.Name)]
public sealed class ExitEvalKillTests(ExitEvalReference reference, ITestOutputHelper output)
{
    private const int MaxKills = 8;
    private const int MaxRuns = 16;

    /// <summary>
    /// A kill inside the run lock's takeover leaves its marker, abandoned only after 30 s (RunLock.MarkerTimeout); meanwhile
    /// every run stops with the retryable <c>lock_held</c>. The finishing runs wait that out.
    /// </summary>
    private static readonly TimeSpan FinishingWindow = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RunLimit = TimeSpan.FromMinutes(2);

    [Fact]
    public async Task Deliver_HostKilledAtSeededRandomTimes_EndsLikeAnUninterruptedRun()
    {
        var seed = int.TryParse(Environment.GetEnvironmentVariable("KODEMANCER_EVAL_SEED"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)
            ? s : 2026_1210;
        var random = new Random(seed);
        TimeSpan length;
        using (var clean = new ExitEval())
        {
            await clean.Approve();
            var watch = Stopwatch.StartNew();
            Assert.True(await RunAsync(clean, null) == 0, "uninterrupted host run: " + clean.Output);
            length = watch.Elapsed;
            Assert.Equal(reference.Snapshot, clean.Snapshot());
        }

        using var eval = new ExitEval();
        await eval.Approve();
        var log = new List<string> { $"seed {seed}, uninterrupted run {length.TotalMilliseconds:F0} ms" };
        int? code = null;
        for (int kills = 0, runs = 0; kills < MaxKills && runs < MaxRuns && code != 0; runs++)
        {
            // Within the first 60% of an uninterrupted run, so the first run is always killed before it can finish.
            var after = TimeSpan.FromMilliseconds(random.Next(100, Math.Max(200, (int)(length.TotalMilliseconds * 0.6))));
            var before = StateText(eval);
            code = await RunAsync(eval, after);
            // A kill counts only if the run had moved the spec's state (else it may have landed before the host started).
            log.Add(code is { } c ? $"exited {c}"
                : $"killed after {after.TotalMilliseconds:F0} ms{(StateText(eval) != before ? " (progressed)" : "")}");
            kills += code is null ? 1 : 0;
            // 1 is a retryable stop (the next run resumes); any other end than success waits for a human and fails the eval.
            Assert.True(code is null or 0 or 1, Trace(eval, log));
        }
        for (var finishing = Stopwatch.StartNew(); code != 0 && finishing.Elapsed < FinishingWindow;)
        {
            code = await RunAsync(eval, null);
            log.Add($"finishing run exited {code}");
            if (code != 1)
                break;
            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        var trace = Trace(eval, log);
        output.WriteLine(trace); // the seed, kill times, host output and state, for CI logs
        Assert.True(code == 0, trace);
        Assert.Contains(log, l => l.StartsWith("killed", StringComparison.Ordinal) && l.EndsWith("(progressed)", StringComparison.Ordinal));
        ExitEvalChecks.Delivered(eval);
        Assert.Equal(reference.Snapshot, eval.Snapshot());
    }

    /// <summary>What a failure needs: the seed and kill times, the host output and the state file.</summary>
    private static string Trace(ExitEval eval, List<string> log) => $"{string.Join("; ", log)}\n{eval.Output}\nstate: {StateText(eval)}";

    private static string StateText(ExitEval eval) =>
        File.Exists(eval.Paths.StateFile(ExitEval.Spec)) ? File.ReadAllText(eval.Paths.StateFile(ExitEval.Spec)) : "(none)";

    /// <summary>The host's exit code, or null when it was killed after <paramref name="killAfter"/>.</summary>
    private static async Task<int?> RunAsync(ExitEval eval, TimeSpan? killAfter)
    {
        using var process = eval.StartHost();
        using var limit = new CancellationTokenSource(killAfter ?? RunLimit);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Assert.True(killAfter is not null, $"the host did not finish within {RunLimit}: {eval.Output}");
            return null;
        }
    }
}

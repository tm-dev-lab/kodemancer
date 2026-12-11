using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Kodemancer.Testing.Evals;

/// <summary>Outcome of one check.</summary>
public sealed record CheckResult(string Kind, string Target, bool Passed, string Detail);

/// <summary>Runs <see cref="EvalCheck"/>s against a workspace.</summary>
public static class CheckEvaluator
{
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(2);

    /// <summary>How long to wait for a killed process tree to exit before giving up on it.</summary>
    public static readonly TimeSpan KillWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Evaluates one check. Expected failures (missing files, I/O errors, regex timeouts, a command
    /// that times out) become a failed <see cref="CheckResult"/>; only cancellation of
    /// <paramref name="cancellationToken"/> escapes, as <see cref="OperationCanceledException"/>.
    /// <paramref name="clock"/> measures the command limit (M3-40: tests move it by hand, so the limit never races the
    /// command's start-up); the wait after a kill stays on real time.
    /// </summary>
    public static async Task<CheckResult> EvaluateAsync(
        EvalCheck check, string workspace, CancellationToken cancellationToken, TimeSpan? commandTimeout = null,
        TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(check);
        try
        {
            return check switch
            {
                EvalCheck.FileExists c => Result(c, c.Path, ReadFile(workspace, c.Path) is not null, "file missing"),
                EvalCheck.FileContains c => Result(c, c.Path,
                    ReadFile(workspace, c.Path)?.Contains(c.Text, StringComparison.Ordinal) == true, $"text not found: {c.Text}"),
                EvalCheck.FileNotContains c => Result(c, c.Path,
                    ReadFile(workspace, c.Path) is { } text && !text.Contains(c.Text, StringComparison.Ordinal),
                    $"file missing or text present: {c.Text}"),
                EvalCheck.TestCount c => CountTests(c, workspace),
                EvalCheck.CommandExitsZero c => await RunCommandAsync(c, workspace, commandTimeout ?? CommandTimeout, clock ?? TimeProvider.System, cancellationToken)
                    .ConfigureAwait(false),
                _ => new CheckResult(check.Kind, "", false, "unknown check"),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new CheckResult(check.Kind, "", false, $"i/o error: {e.Message}");
        }
    }

    private static CheckResult Result(EvalCheck check, string target, bool passed, string failure) =>
        new(check.Kind, target, passed, passed ? "ok" : failure);

    private static string? ReadFile(string workspace, string relative) =>
        ScriptedWriteRunner.TryResolve(workspace, relative, out var full) && File.Exists(full) ? File.ReadAllText(full) : null;

    private static CheckResult CountTests(EvalCheck.TestCount check, string workspace)
    {
        Regex regex;
        try
        {
            regex = new Regex(check.Pattern, RegexOptions.Multiline, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException e)
        {
            return new(check.Kind, check.Files, false, $"invalid pattern: {e.Message}");
        }
        int count;
        try
        {
            count = Directory.EnumerateFiles(workspace, check.Files, SearchOption.AllDirectories)
                .Sum(f => regex.Count(File.ReadAllText(f)));
        }
        catch (RegexMatchTimeoutException)
        {
            return new(check.Kind, check.Files, false, "pattern timed out");
        }
        catch (ArgumentException e)
        {
            return new(check.Kind, check.Files, false, $"invalid file pattern: {e.Message}");
        }
        var passed = count >= check.Min && (check.Max is not { } max || count <= max);
        var need = check.Max is { } m
            ? string.Create(CultureInfo.InvariantCulture, $"{check.Min}..{m}")
            : string.Create(CultureInfo.InvariantCulture, $"{check.Min}");
        return new(check.Kind, check.Files, passed,
            string.Create(CultureInfo.InvariantCulture, $"found {count}, need {need}"));
    }

    private static async Task<CheckResult> RunCommandAsync(
        EvalCheck.CommandExitsZero check, string workspace, TimeSpan limit, TimeProvider clock, CancellationToken cancellationToken)
    {
        var target = string.Join(' ', check.Args.Prepend(check.Command));
        var info = new ProcessStartInfo(check.Command)
        {
            WorkingDirectory = workspace,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var arg in check.Args)
        {
            info.ArgumentList.Add(arg);
        }
        Process process;
        try
        {
            process = Process.Start(info) ?? throw new InvalidOperationException("process did not start");
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return new(check.Kind, target, false, $"could not start: {e.Message}");
        }
        // The limit starts once the process exists, so a slow start (or a failed one) is never charged twice.
        using var limitSource = new CancellationTokenSource(limit, clock);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limitSource.Token);
        using (process)
        {
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new(check.Kind, target, false, "timed out");
            }
            finally
            {
                // Timeout or caller cancellation: the tree must be gone before the workspace is
                // deleted, or it keeps files open there (Windows) and outlives the run.
                await KillTreeAsync(process).ConfigureAwait(false);
            }
            var passed = process.ExitCode == 0;
            var tail = (await stderr.ConfigureAwait(false)).Trim();
            return new(check.Kind, target, passed,
                passed ? "ok" : string.Create(CultureInfo.InvariantCulture, $"exit {process.ExitCode}: {Tail(tail)}"));
        }
    }

    /// <summary>Kills the whole tree if the process is still running, then waits briefly for it to exit.</summary>
    private static async Task KillTreeAsync(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return;
            }
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception)
        {
            // Already exited between the check and the kill, or access denied: nothing left to kill here.
            Trace.TraceWarning($"eval command kill: {e.Message}");
        }
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(KillWait).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Trace.TraceWarning($"eval command did not exit within {KillWait} after kill");
        }
    }

    private static string Tail(string text) => text.Length <= 400 ? text : text[^400..];
}

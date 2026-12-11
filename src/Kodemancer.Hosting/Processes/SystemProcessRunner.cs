using System.Collections;
using System.ComponentModel;
using System.Diagnostics;

namespace Kodemancer.Hosting.Processes;

/// <summary>How a run ended: on its own, killed at the time limit, or killed because the caller cancelled.</summary>
public enum ProcessEnd
{
    Exited,
    TimedOut,
    Canceled,
}

/// <summary>A finished process: exit code and its output (stdout and stderr together, for the error detail).</summary>
public sealed record ProcessOutcome(int ExitCode, string Output, ProcessEnd End = ProcessEnd.Exited)
{
    /// <summary>Standard output alone, when the runner kept it apart (<see cref="Output"/> joins both streams); null otherwise.</summary>
    public string? StandardOutput { get; init; }
}

/// <summary>Runs one program with an argument list (never a command string) in a folder. Tests use a recording fake.</summary>
public interface IProcessRunner
{
    /// <summary>
    /// Null when the program cannot be started (not installed). A timeout or a cancellation of <paramref name="ct"/> kills
    /// it and is exit code -1 with <see cref="ProcessOutcome.End"/> saying which.
    /// </summary>
    Task<ProcessOutcome?> RunAsync(string program, IReadOnlyList<string> args, string workingDirectory, CancellationToken ct);
}

/// <summary>
/// The real runner: no shell, no window, output captured, killed (with its tree) after the timeout. The environment is
/// the app's own (or <c>environment</c>, for tests) minus Git's repository redirects (<see cref="RepositoryRedirects"/>),
/// plus the no-prompt pins.
/// For git and tools like it: output is read as UTF-8 (M3-38), so a program writing in the console code page reads wrongly.
/// </summary>
public sealed class SystemProcessRunner(TimeSpan? timeout = null, IReadOnlyDictionary<string, string>? environment = null) : IProcessRunner
{
    /// <summary>
    /// DLV-087: the variables that send Git to another repository than the folder it runs in. Exactly these names: the
    /// <c>GIT_CONFIG_*</c> variables and the identity stay (they are the user's settings). Mirrors the repository part of
    /// Core's <c>CommandEnvironment.GitInjectionPrefixes</c>, which also drops config variables and so is not reused.
    /// </summary>
    public static readonly IReadOnlyList<string> RepositoryRedirects =
        ["GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_COMMON_DIR", "GIT_OBJECT_DIRECTORY", "GIT_NAMESPACE"];

    /// <summary>Git must not stop to ask (an editor, a pager or a credential prompt) behind a window that has none.</summary>
    public static readonly IReadOnlyDictionary<string, string> Pinned = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["GIT_TERMINAL_PROMPT"] = "0",
        ["GIT_EDITOR"] = "true",
        ["GIT_PAGER"] = "cat",
    };

    private static readonly System.Text.UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>How long to wait for a killed tree to exit before returning anyway.</summary>
    public static readonly TimeSpan KillWait = TimeSpan.FromSeconds(5);

    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(30);

    public async Task<ProcessOutcome?> RunAsync(string program, IReadOnlyList<string> args, string workingDirectory, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        var info = new ProcessStartInfo(program)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            // Git writes UTF-8; Windows would otherwise decode it with the console's OEM code page (M3-38 CI: "Zoë" read as "Zo├½").
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        foreach (var a in args)
            info.ArgumentList.Add(a);
        Prepare(info.Environment, environment);
        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException)
        {
            return null;
        }
        if (process is null)
            return null;
        using (process)
        {
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(_timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await WaitForKilledAsync(process).ConfigureAwait(false);
                return ct.IsCancellationRequested
                    ? new ProcessOutcome(-1, $"{program} was stopped", ProcessEnd.Canceled)
                    : new ProcessOutcome(-1, $"{program} did not finish within {_timeout.TotalSeconds:0} s", ProcessEnd.TimedOut);
            }
            var outText = await stdout.ConfigureAwait(false);
            return new ProcessOutcome(process.ExitCode, outText + (await stderr.ConfigureAwait(false))) { StandardOutput = outText };
        }
    }

    /// <summary>
    /// M3-40: after a kill, waits (bounded by <see cref="KillWait"/>) until the process is gone, so the caller never
    /// deletes or reuses the folder while the dying process still holds it (Windows keeps the working directory open).
    /// </summary>
    private static async Task WaitForKilledAsync(Process process)
    {
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(KillWait).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Trace.TraceWarning($"{process.StartInfo.FileName} did not exit within {KillWait} after kill");
        }
    }

    /// <summary>Fills a child's environment: <paramref name="source"/> when given (else the inherited one), DLV-087, pins.</summary>
    public static void Prepare(IDictionary<string, string?> target, IReadOnlyDictionary<string, string>? source)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (source is not null)
        {
            target.Clear();
            foreach (var (name, value) in source)
                target[name] = value;
        }
        // Names are case-insensitive on Windows: compare the same way everywhere, a redirect is never kept by its case.
        foreach (var name in target.Keys.Where(k => RepositoryRedirects.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
            target.Remove(name);
        foreach (var (name, value) in Pinned)
            target[name] = value;
    }

    /// <summary>The current process's environment as a dictionary (a starting point for <c>environment</c>).</summary>
    public static Dictionary<string, string> CurrentEnvironment()
    {
        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            if (e.Key is string name && e.Value is string value)
                copy[name] = value;
        }
        return copy;
    }
}

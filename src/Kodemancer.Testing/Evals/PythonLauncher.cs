using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Kodemancer.Testing.Evals;

/// <summary>
/// How Python 3 is started on this machine: <c>python3</c>, <c>python</c> or (Windows) <c>py -3</c>. The eval
/// scenarios write <c>{python}</c> and the harness substitutes <see cref="Display"/>, so the same scenario runs on
/// Linux (<c>python3</c>) and on Windows (<c>python</c> or <c>py -3</c>).
/// </summary>
public sealed partial record PythonLauncher(string Executable, IReadOnlyList<string> PrefixArgs, string Version)
{
    /// <summary>The placeholder scenarios use for the launcher.</summary>
    public const string Placeholder = "{python}";

    /// <summary>The probe gives up on a candidate after this long.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    private static readonly Lazy<PythonLauncher?> DetectedLauncher = new(() => Detect(OperatingSystem.IsWindows(), RunProcess));

    /// <summary>The launcher as command text, e.g. <c>py -3</c>.</summary>
    public string Display => string.Join(' ', PrefixArgs.Prepend(Executable));

    /// <summary>The launcher of this machine, probed once per process; null when no Python 3 was found.</summary>
    public static PythonLauncher? Detected => DetectedLauncher.Value;

    /// <summary>The candidates in probe order: <c>python3</c>, <c>python</c>, then <c>py -3</c> on Windows.</summary>
    public static IReadOnlyList<(string Executable, string[] PrefixArgs)> Candidates(bool windows) =>
        windows ? [("python3", []), ("python", []), ("py", ["-3"])] : [("python3", []), ("python", [])];

    /// <summary>The candidates as text, for messages (<c>python3, python, py -3</c>).</summary>
    public static string CandidatesText(bool windows) =>
        string.Join(", ", Candidates(windows).Select(c => string.Join(' ', c.PrefixArgs.Prepend(c.Executable))));

    /// <summary>
    /// The first candidate whose <c>--version</c> exits 0 and reports Python 3. The Microsoft Store alias (exits
    /// non-zero, prints nothing) and Python 2 are rejected. <paramref name="run"/> returns the exit code and the
    /// combined output, or null when the program could not start or timed out.
    /// </summary>
    public static PythonLauncher? Detect(bool windows, Func<string, IReadOnlyList<string>, (int ExitCode, string Output)?> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        foreach (var (exe, prefix) in Candidates(windows))
        {
            if (run(exe, [.. prefix, "--version"]) is { } result && IsPython3(result.ExitCode, result.Output) is { } version)
            {
                return new PythonLauncher(exe, prefix, version);
            }
        }
        return null;
    }

    /// <summary>The version text (<c>3.12.1</c>) when the probe output is a Python 3 answer, else null.</summary>
    public static string? IsPython3(int exitCode, string? output)
    {
        if (exitCode != 0 || string.IsNullOrWhiteSpace(output))
        {
            return null;
        }
        var match = VersionLine().Match(output);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static (int ExitCode, string Output)? RunProcess(string exe, IReadOnlyList<string> args)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }
        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(ProbeTimeout))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
            // Python 2 printed the version on stderr; read both.
            return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^\s*Python\s+(3\.\d+(?:\.\d+)?\S*)", RegexOptions.CultureInvariant | RegexOptions.Multiline, 1000)]
    private static partial Regex VersionLine();
}

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Kodemancer.Testing.Evals;

/// <summary>
/// One way to start a tool: <see cref="Run"/> is the launcher (program and fixed leading arguments) that
/// <c>{tool:&lt;id&gt;}</c> becomes; the probe runs <see cref="Run"/> followed by <see cref="Check"/>.
/// <see cref="Os"/> limits the probe to one OS (<c>windows</c>, <c>linux</c> or <c>macos</c>); null means any.
/// </summary>
public sealed record ToolProbe(IReadOnlyList<string> Run, IReadOnlyList<string> Check, string? Os = null)
{
    /// <summary>The probe as command text, for messages.</summary>
    public string Display => string.Join(' ', Run.Concat(Check));
}

/// <summary>
/// A tool a scenario needs, as scenario data: an id, the probes in order and the pattern the probe output
/// (stdout and stderr together) must match. Kodemancer knows no tool by name.
/// </summary>
public sealed record ToolSpec(string Id, string Expect, IReadOnlyList<ToolProbe> Probes)
{
    /// <summary>Identity of the spec by content (records compare lists by reference).</summary>
    internal string Key => string.Join('\u001f', new[] { Id, Expect }.Concat(Probes.Select(p =>
        string.Join('\u001e', p.Os ?? "", string.Join('\u001d', p.Run), string.Join('\u001d', p.Check)))));
}

/// <summary>How a declared tool resolved on this machine: the launcher, or null; and the probes tried.</summary>
public sealed record ToolResolution(string Id, IReadOnlyList<string>? Run, IReadOnlyList<string> Tried)
{
    public bool Found => Run is not null;

    /// <summary>The launcher as command text (several words when the probe has fixed leading arguments).</summary>
    public string? Display => Run is null ? null : string.Join(' ', Run);

    /// <summary>The probes tried, for messages (<c>none for this OS</c> when no probe applies).</summary>
    public string TriedText => Tried.Count == 0 ? "no probe for this OS" : string.Join(", ", Tried);
}

/// <summary>Runs a probe: the exit code and the combined output, or null when it could not start or timed out.</summary>
public delegate (int ExitCode, string Output)? ProbeRunner(string executable, IReadOnlyList<string> args);

/// <summary>
/// Resolves scenario tools generically: the first probe for this OS that exits 0 and whose output matches the
/// spec's pattern wins (a program that exits non-zero, or prints nothing, is just a failed probe). Each distinct
/// spec is resolved once per resolver; <see cref="System"/> is shared by the whole process.
/// </summary>
public sealed class ToolResolver(ProbeRunner run, string os)
{
    /// <summary>The OS names probes may be limited to.</summary>
    public static readonly IReadOnlySet<string> KnownOs = new HashSet<string>(StringComparer.Ordinal) { "windows", "linux", "macos" };

    /// <summary>The probe gives up on a program after this long.</summary>
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);

    private static readonly Lazy<ToolResolver> SystemResolver = new(() => new ToolResolver(RunProcess, CurrentOs));

    private readonly ConcurrentDictionary<string, Lazy<ToolResolution>> _cache = new(StringComparer.Ordinal);

    /// <summary>The resolver of this machine, with real processes.</summary>
    public static ToolResolver System => SystemResolver.Value;

    public static string CurrentOs =>
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";

    public string Os { get; } = os;

    /// <summary>The probes that apply on this resolver's OS, in order.</summary>
    public IReadOnlyList<ToolProbe> ProbesFor(ToolSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return spec.Probes.Where(p => p.Os is null || string.Equals(p.Os, Os, StringComparison.Ordinal)).ToArray();
    }

    /// <summary>Resolves <paramref name="spec"/> (cached by content). An invalid pattern resolves to not found.</summary>
    public ToolResolution Resolve(ToolSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return _cache.GetOrAdd(spec.Key, _ => new Lazy<ToolResolution>(() => Probe(spec))).Value;
    }

    private ToolResolution Probe(ToolSpec spec)
    {
        var probes = ProbesFor(spec);
        var tried = probes.Select(p => p.Display).ToArray();
        Regex expect;
        try
        {
            expect = new Regex(spec.Expect, RegexOptions.CultureInvariant | RegexOptions.Multiline, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            return new ToolResolution(spec.Id, null, tried);
        }
        foreach (var probe in probes)
        {
            if (probe.Run.Count > 0
                && run(probe.Run[0], [.. probe.Run.Skip(1), .. probe.Check]) is { ExitCode: 0 } result
                && !string.IsNullOrWhiteSpace(result.Output) && Matches(expect, result.Output))
            {
                return new ToolResolution(spec.Id, probe.Run, tried);
            }
        }
        return new ToolResolution(spec.Id, null, tried);
    }

    private static bool Matches(Regex expect, string output)
    {
        try
        {
            return expect.IsMatch(output);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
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
            // Some programs print their version on stderr; read both.
            return (process.ExitCode, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}

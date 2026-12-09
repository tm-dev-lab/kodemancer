using System.Diagnostics;
using System.Globalization;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Tools.Commands;

/// <summary>Builds specs for real runner tests: a temp workdir under the run's TMPDIR and an explicit environment.</summary>
internal sealed class CommandFixture : IDisposable
{
    public CommandFixture()
    {
        Dir = Path.Combine(Path.GetTempPath(), "km-cmd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        Environment = CommandEnvironment.Build(
            System.Environment.GetEnvironmentVariables(), Dir, OperatingSystem.IsWindows(),
            new Dictionary<string, string> { ["KM_CHILD"] = "child" });
    }

    public string Dir { get; }

    public IReadOnlyDictionary<string, string> Environment { get; }

    public CommandSpec Spec(string program, params string[] args) =>
        new(program, args, Dir, Environment) { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>Absolute path of a program found through the fixture's PATH.</summary>
    public string Which(string name)
    {
        var r = ProgramResolver.Resolve(name, CommandEnvironment.Get(Environment, "PATH", OperatingSystem.IsWindows()),
            CommandEnvironment.Get(Environment, "PATHEXT", OperatingSystem.IsWindows()), OperatingSystem.IsWindows(), ProgramResolver.IsExecutableFile);
        Assert.True(r.IsSuccess, r.IsSuccess ? null : r.Error);
        return r.Value.Path;
    }

    /// <summary>True when <paramref name="pid"/> is gone (or a zombie) within <paramref name="wait"/>.</summary>
    public static async Task<bool> IsGoneAsync(int pid, TimeSpan wait)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            if (!IsAlive(pid))
            {
                return true;
            }
            if (clock.Elapsed > wait)
            {
                return false;
            }
            await Task.Delay(100);
        }
    }

    /// <summary>The PID on the first non-empty line; a clear assertion failure showing the output otherwise.</summary>
    public static int ParsePid(string text)
    {
        var first = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        Assert.True(int.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out var pid),
            $"expected a PID on the first output line, got: [{text}]");
        return pid;
    }

    /// <summary>The result's termination, exit code and both streams, for assertion messages.</summary>
    public static string Describe(CommandResult r) =>
        $"termination {r.Termination}, exit {r.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "none"}, "
        + $"duration {r.Duration}, start error [{r.StartError}], stdout [{r.Stdout}], stderr [{r.Stderr}]";

    private static bool IsAlive(int pid)
    {
        if (OperatingSystem.IsLinux())
        {
            // A killed orphan may linger as a zombie until its reaper runs; it is no longer running.
            var stat = $"/proc/{pid}/stat";
            try
            {
                var text = File.ReadAllText(stat);
                var state = text[(text.LastIndexOf(')') + 2)..].Split(' ')[0];
                return state is not ("Z" or "X");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
            // scripts/test.sh removes the whole run TMPDIR anyway.
        }
    }
}

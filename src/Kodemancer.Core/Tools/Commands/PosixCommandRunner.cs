using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// POSIX runner (Linux and macOS; used by the Linux tests). LTP-062: the program starts in its own
/// session and process group through <c>setsid</c>, which <c>exec</c>s it in place (the child of
/// .NET is never a group leader, so no fork), making the group id equal to the child's pid; a
/// kill sends SIGKILL to the whole group. stdin is a pipe closed at once (reads see EOF), and the
/// environment is exactly <see cref="CommandSpec.Environment"/>.
/// Gaps, by design: no memory or process caps (LTP-063 needs cgroups on Linux; production runs on
/// Windows with Job Objects), so limits are only inferred from output markers (LTP-064); a
/// descendant that calls <c>setsid</c> itself escapes the group kill.
/// </summary>
public sealed class PosixCommandRunner : ProcessCommandRunner
{
    private const int SigKill = 9;

    private static readonly string[] SetsidLocations = ["/usr/bin/setsid", "/bin/setsid"];

    /// <summary>Path of <c>setsid</c>, or null when absent (then the tree is killed by walking children).</summary>
    public static string? SetsidPath { get; } = SetsidLocations.FirstOrDefault(ProgramResolver.IsExecutableFile);

    private protected override Result<IRunningCommand, string> Start(CommandSpec spec)
    {
        if (spec.Environment.Count == 0)
        {
            return Fail("the command environment is empty");
        }
        var grouped = SetsidPath is not null;
        var info = new ProcessStartInfo(grouped ? SetsidPath! : spec.Program)
        {
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (grouped)
        {
            info.ArgumentList.Add(spec.Program);
        }
        foreach (var a in spec.Arguments)
        {
            info.ArgumentList.Add(a);
        }
        info.Environment.Clear();
        foreach (var (k, v) in spec.Environment)
        {
            info.Environment[k] = v;
        }
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        var exit = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        process.Exited += (_, _) => exit.TrySetResult(SafeExitCode(process));
        try
        {
            if (!process.Start())
            {
                process.Dispose();
                return Fail($"could not start `{spec.Program}`");
            }
        }
        catch (Win32Exception ex)
        {
            process.Dispose();
            return Fail($"could not start `{spec.Program}`: {ex.Message}");
        }
        // LTP-062: nothing can be typed into the command; it sees EOF on its first read.
        process.StandardInput.Close();
        if (process.HasExited)
        {
            exit.TrySetResult(SafeExitCode(process));
        }
        return Result.Ok<IRunningCommand, string>(new Running(process, grouped, exit.Task));
    }

    private static int SafeExitCode(Process p)
    {
        try
        {
            return p.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    private static Result<IRunningCommand, string> Fail(string message) => Result.Fail<IRunningCommand, string>(message);

    /// <summary>Sends <paramref name="signal"/> to <paramref name="pid"/> (negative: a process group). True on success.</summary>
    internal static bool Signal(int pid, int signal)
    {
        try
        {
            // The runtime's own shim maps PAL signal numbers (PAL_SIGKILL = 9, PAL_NONE = 0) on every Unix.
            return SystemNativeKill(pid, signal) == 0;
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            return LibcKill(pid, signal) == 0;
        }
    }

    [DllImport("libSystem.Native", EntryPoint = "SystemNative_Kill")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int SystemNativeKill(int pid, int signal);

    [DllImport("libc", EntryPoint = "kill")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int LibcKill(int pid, int signal);

    private sealed class Running(Process process, bool grouped, Task<int> exit) : IRunningCommand
    {
        private readonly int _pid = process.Id;

        public Stream Stdout => process.StandardOutput.BaseStream;

        public Stream Stderr => process.StandardError.BaseStream;

        public Task<int> Exit => exit;

        public Task<CommandTermination> LimitTripped { get; } = new TaskCompletionSource<CommandTermination>().Task;

        public void KillTree()
        {
            if (grouped)
            {
                // Group id == pid (setsid). ESRCH when the group is already empty is fine.
                Signal(-_pid, SigKill);
            }
            try
            {
                // Also covers the instant before setsid ran, and the no-setsid fallback.
                process.Kill(entireProcessTree: !grouped);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                Trace.TraceInformation($"command kill of {_pid}: {ex.Message}");
            }
        }

        public void Dispose() => process.Dispose();
    }
}

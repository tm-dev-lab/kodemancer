using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Kodemancer.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace Kodemancer.Core.Tools.Commands.Windows;

/// <summary>
/// Windows runner (LTP-053, LTP-062, LTP-063, LTP-064). Lifecycle per command:
/// <list type="number">
/// <item>create a Job Object with kill-on-close, no breakaway, the active-process and job-memory caps, and a completion port;</item>
/// <item>create the stdout/stderr pipes and a NUL stdin, and pass only those three handles through
/// <c>PROC_THREAD_ATTRIBUTE_HANDLE_LIST</c>;</item>
/// <item><c>CreateProcess</c> with <c>CREATE_SUSPENDED | CREATE_NO_WINDOW</c>, an explicit Unicode environment block, the
/// resolved program as application name (no search) and a <c>CommandLineToArgvW</c>-quoted command line;</item>
/// <item>assign the process to the job while suspended (race-free: it has run no code), then resume it;</item>
/// <item>timeout, stop, a tripped limit or the end of the main process terminates the job; disposing closes it (kill-on-close as a backstop).</item>
/// </list>
/// </summary>
public sealed class WindowsCommandRunner : ProcessCommandRunner
{
    private const int PipeBufferBytes = 64 * 1024;

    private protected override Result<IRunningCommand, string> Start(CommandSpec spec)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Result.Fail<IRunningCommand, string>("the Windows command runner only runs on Windows");
        }
        try
        {
            return Result.Ok<IRunningCommand, string>(Launch(spec));
        }
        catch (Win32Exception ex)
        {
            // Decision Log Q2: error 740 (ERROR_ELEVATION_REQUIRED) gets the elevation guidance, not a denial (LTP-018).
            return Result.Fail<IRunningCommand, string>(ElevationGuidance.StartFailure(spec.Program, ex.Message, ex.NativeErrorCode));
        }
    }

    [SupportedOSPlatform("windows")]
    private static Running Launch(CommandSpec spec)
    {
        string application;
        string commandLine;
        if (spec.IsBatchFile)
        {
            if (WindowsCommandLine.CheckBatchArguments(spec.Arguments) is { } refused)
            {
                throw new Win32Exception(87, refused);
            }
            application = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            commandLine = WindowsCommandLine.ForBatch(application, spec.Program, spec.Arguments);
        }
        else
        {
            application = spec.Program;
            commandLine = WindowsCommandLine.ForExecutable(spec.Program, spec.Arguments);
        }

        var job = JobObject.Create(spec.Limits);
        var handles = new List<IDisposable>();
        try
        {
            var (outRead, outWrite) = CreatePipe();
            handles.Add(outWrite);
            handles.Add(outRead);
            var (errRead, errWrite) = CreatePipe();
            handles.Add(errWrite);
            handles.Add(errRead);
            var nul = OpenNul();
            handles.Add(nul);

            var info = CreateSuspended(application, commandLine, spec, nul, outWrite, errWrite);
            var process = new SafeKernelHandle(info.Process);
            using (var thread = new SafeKernelHandle(info.Thread))
            {
                // The child holds its own copies now; the parent's write ends must close or EOF never comes.
                outWrite.Dispose();
                errWrite.Dispose();
                nul.Dispose();
                if (!job.TryAssign(process, out var assignError))
                {
                    NativeMethods.TerminateProcess(process, 1);
                    process.Dispose();
                    throw new Win32Exception(assignError, "AssignProcessToJobObject failed");
                }
                if (NativeMethods.ResumeThread(thread) == uint.MaxValue)
                {
                    var error = Marshal.GetLastPInvokeError();
                    job.Terminate();
                    process.Dispose();
                    throw new Win32Exception(error, "ResumeThread failed");
                }
            }
            var stdout = new FileStream(outRead, FileAccess.Read, 1, isAsync: false);
            var stderr = new FileStream(errRead, FileAccess.Read, 1, isAsync: false);
            return new Running(job, process, stdout, stderr);
        }
        catch
        {
            foreach (var h in handles)
            {
                h.Dispose();
            }
            job.Dispose();
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private static NativeMethods.ProcessInformation CreateSuspended(
        string application, string commandLine, CommandSpec spec, SafeHandle stdin, SafeHandle stdout, SafeHandle stderr)
    {
        var inherited = new[] { stdin.DangerousGetHandle(), stdout.DangerousGetHandle(), stderr.DangerousGetHandle() };
        var size = IntPtr.Zero;
        NativeMethods.InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        var attributes = Marshal.AllocHGlobal(size);
        var handleArray = Marshal.AllocHGlobal(IntPtr.Size * inherited.Length);
        var cmd = Marshal.StringToHGlobalUni(commandLine);
        var env = Marshal.StringToHGlobalUni(WindowsCommandLine.EnvironmentBlock(spec.Environment));
        var listReady = false;
        try
        {
            Marshal.Copy(inherited, 0, handleArray, inherited.Length);
            if (!NativeMethods.InitializeProcThreadAttributeList(attributes, 1, 0, ref size))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "InitializeProcThreadAttributeList failed");
            }
            listReady = true;
            if (!NativeMethods.UpdateProcThreadAttribute(attributes, 0, NativeMethods.ProcThreadAttributeHandleList,
                handleArray, new IntPtr(IntPtr.Size * inherited.Length), IntPtr.Zero, IntPtr.Zero))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "UpdateProcThreadAttribute failed");
            }
            var si = new NativeMethods.StartupInfoEx
            {
                StartupInfo = new NativeMethods.StartupInfo
                {
                    Cb = Marshal.SizeOf<NativeMethods.StartupInfoEx>(),
                    Flags = NativeMethods.StartfUseStdHandles,
                    StdInput = inherited[0],
                    StdOutput = inherited[1],
                    StdError = inherited[2],
                },
                AttributeList = attributes,
            };
            const uint flags = NativeMethods.CreateSuspended | NativeMethods.CreateNoWindow
                | NativeMethods.ExtendedStartupInfoPresent | NativeMethods.CreateUnicodeEnvironment;
            if (!NativeMethods.CreateProcess(application, cmd, IntPtr.Zero, IntPtr.Zero, true, flags, env,
                spec.WorkingDirectory, ref si, out var pi))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
            return pi;
        }
        finally
        {
            if (listReady)
            {
                NativeMethods.DeleteProcThreadAttributeList(attributes);
            }
            Marshal.FreeHGlobal(attributes);
            Marshal.FreeHGlobal(handleArray);
            Marshal.FreeHGlobal(cmd);
            Marshal.FreeHGlobal(env);
        }
    }

    /// <summary>A pipe whose write end is inheritable and read end is not.</summary>
    [SupportedOSPlatform("windows")]
    private static (SafeFileHandle Read, SafeKernelHandle Write) CreatePipe()
    {
        var sa = new NativeMethods.SecurityAttributes { Length = Marshal.SizeOf<NativeMethods.SecurityAttributes>() };
        if (!NativeMethods.CreatePipe(out var read, out var write, ref sa, PipeBufferBytes))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreatePipe failed");
        }
        var readHandle = new SafeFileHandle(read, ownsHandle: true);
        var writeHandle = new SafeKernelHandle(write);
        if (!NativeMethods.SetHandleInformation(write, NativeMethods.HandleFlagInherit, NativeMethods.HandleFlagInherit))
        {
            var error = Marshal.GetLastPInvokeError();
            readHandle.Dispose();
            writeHandle.Dispose();
            throw new Win32Exception(error, "SetHandleInformation failed");
        }
        return (readHandle, writeHandle);
    }

    /// <summary>LTP-062: stdin is the NUL device, so a prompt reads EOF instead of blocking.</summary>
    [SupportedOSPlatform("windows")]
    private static SafeKernelHandle OpenNul()
    {
        var sa = new NativeMethods.SecurityAttributes { Length = Marshal.SizeOf<NativeMethods.SecurityAttributes>(), InheritHandle = 1 };
        var nul = NativeMethods.CreateFile("NUL", NativeMethods.GenericRead, NativeMethods.FileShareReadWrite, ref sa,
            NativeMethods.OpenExisting, 0, IntPtr.Zero);
        if (nul.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            nul.Dispose();
            throw new Win32Exception(error, "opening NUL failed");
        }
        return nul;
    }

    [SupportedOSPlatform("windows")]
    private sealed class Running : IRunningCommand
    {
        private readonly JobObject _job;
        private readonly SafeKernelHandle _process;
        private readonly ProcessWaitHandle _waitable;
        private readonly RegisteredWaitHandle _registration;
        private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Running(JobObject job, SafeKernelHandle process, Stream stdout, Stream stderr)
        {
            _job = job;
            _process = process;
            Stdout = stdout;
            Stderr = stderr;
            _waitable = new ProcessWaitHandle(process);
            _registration = ThreadPool.RegisterWaitForSingleObject(_waitable, (_, _) => OnExit(), null, Timeout.Infinite, executeOnlyOnce: true);
        }

        public Stream Stdout { get; }

        public Stream Stderr { get; }

        public Task<int> Exit => _exit.Task;

        public Task<CommandTermination> LimitTripped => _job.LimitTripped;

        public void KillTree() => _job.Terminate();

        public void Dispose()
        {
            // Unregister with an event so an exit callback already running finishes before the handle goes away.
            using (var unregistered = new ManualResetEvent(false))
            {
                if (_registration.Unregister(unregistered) && !unregistered.WaitOne(TimeSpan.FromSeconds(5)))
                {
                    Trace.TraceWarning("command exit callback did not finish within 5 s of dispose");
                }
            }
            _job.Dispose();
            Stdout.Dispose();
            Stderr.Dispose();
            _waitable.Dispose();
            _process.Dispose();
            _exit.TrySetResult(-1);
        }

        private void OnExit()
        {
            bool ok;
            uint code;
            try
            {
                ok = NativeMethods.GetExitCodeProcess(_process, out code);
            }
            catch (ObjectDisposedException)
            {
                // Disposed after the wait timed out; a pool-thread exception would end the process.
                _exit.TrySetResult(-1);
                return;
            }
            if (ok)
            {
                _exit.TrySetResult(unchecked((int)code));
            }
            else
            {
                Trace.TraceWarning($"GetExitCodeProcess failed (error {Marshal.GetLastPInvokeError()})");
                _exit.TrySetResult(-1);
            }
        }
    }

    /// <summary>Waits on a process handle it does not own (the <see cref="SafeKernelHandle"/> outlives it).</summary>
    [SupportedOSPlatform("windows")]
    private sealed class ProcessWaitHandle : WaitHandle
    {
        public ProcessWaitHandle(SafeKernelHandle process) =>
            SafeWaitHandle = new SafeWaitHandle(process.DangerousGetHandle(), ownsHandle: false);
    }
}

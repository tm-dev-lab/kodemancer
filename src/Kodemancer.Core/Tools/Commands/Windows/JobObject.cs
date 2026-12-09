using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kodemancer.Core.Tools.Commands.Windows;

/// <summary>
/// A Job Object holding one command tree (LTP-062, LTP-063, LTP-064):
/// kill-on-close (closing the last handle kills every member), no breakaway, die on unhandled
/// exception (no error dialog can hang a windowless child), an active-process cap and a job-wide
/// committed-memory cap. An IO completion port receives the job's notifications; the first limit
/// message is recorded as the verdict and the whole tree is terminated at once, so the tree dies
/// from a known cause instead of failing allocations or spawns at random.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class JobObject : IDisposable
{
    private static readonly UIntPtr JobKey = new(1);
    private static readonly UIntPtr StopKey = new(2);

    private readonly SafeKernelHandle _job;
    private readonly SafeKernelHandle _port;
    private readonly Thread _monitor;
    private readonly TaskCompletionSource<CommandTermination> _limit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    private JobObject(SafeKernelHandle job, SafeKernelHandle port)
    {
        _job = job;
        _port = port;
        _monitor = new Thread(Monitor) { IsBackground = true, Name = "kodemancer-job-monitor" };
        _monitor.Start();
    }

    /// <summary>Completes with the limit that tripped; terminated by then.</summary>
    public Task<CommandTermination> LimitTripped => _limit.Task;

    /// <summary>Creates the job with <paramref name="limits"/> and its notification port. Throws <see cref="Win32Exception"/> on failure.</summary>
    public static JobObject Create(ResourceLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var job = NativeMethods.CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateJobObject failed");
        }
        SafeKernelHandle? port = null;
        try
        {
            var info = new NativeMethods.JobObjectExtendedLimitInformation
            {
                BasicLimitInformation = new NativeMethods.JobObjectBasicLimitInformation
                {
                    // No JOB_OBJECT_LIMIT_BREAKAWAY_OK / SILENT_BREAKAWAY_OK: nothing may leave the job (LTP-062).
                    LimitFlags = NativeMethods.JobObjectLimitKillOnJobClose
                        | NativeMethods.JobObjectLimitDieOnUnhandledException
                        | NativeMethods.JobObjectLimitActiveProcess
                        | NativeMethods.JobObjectLimitJobMemory,
                    ActiveProcessLimit = (uint)limits.MaxProcesses,
                },
                JobMemoryLimit = (nuint)(ulong)Math.Min(limits.MemoryBytes, Environment.Is64BitProcess ? long.MaxValue : uint.MaxValue),
            };
            Check(NativeMethods.SetInformationJobObject(
                job, NativeMethods.JobObjectExtendedLimitInformationClass, ref info, Marshal.SizeOf<NativeMethods.JobObjectExtendedLimitInformation>()),
                "SetInformationJobObject(limits)");
            port = NativeMethods.CreateIoCompletionPort(new IntPtr(-1), IntPtr.Zero, UIntPtr.Zero, 1);
            if (port.IsInvalid)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "CreateIoCompletionPort failed");
            }
            var assoc = new NativeMethods.JobObjectAssociateCompletionPort
            {
                CompletionKey = (IntPtr)(nint)JobKey,
                CompletionPort = port.DangerousGetHandle(),
            };
            Check(NativeMethods.SetInformationJobObject(
                job, NativeMethods.JobObjectAssociateCompletionPortClass, ref assoc, Marshal.SizeOf<NativeMethods.JobObjectAssociateCompletionPort>()),
                "SetInformationJobObject(completion port)");
            return new JobObject(job, port);
        }
        catch
        {
            port?.Dispose();
            job.Dispose();
            throw;
        }
    }

    /// <summary>Puts a (suspended) process into the job before it runs any code (LTP-062).</summary>
    public bool TryAssign(SafeKernelHandle process, out int error)
    {
        var ok = NativeMethods.AssignProcessToJobObject(_job, process);
        error = ok ? 0 : Marshal.GetLastPInvokeError();
        return ok;
    }

    /// <summary>Kills every process in the job (timeout, stop, leftovers after the main exit). Idempotent.</summary>
    public void Terminate()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }
        try
        {
            if (!NativeMethods.TerminateJobObject(_job, 1))
            {
                Trace.TraceWarning($"TerminateJobObject failed (error {Marshal.GetLastPInvokeError()})");
            }
        }
        catch (ObjectDisposedException)
        {
            // Disposed concurrently: closing the job already killed the tree (kill-on-close).
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        if (NativeMethods.PostQueuedCompletionStatus(_port, 0, StopKey, IntPtr.Zero))
        {
            _monitor.Join(TimeSpan.FromSeconds(5));
        }
        else
        {
            Trace.TraceWarning($"job monitor stop failed (error {Marshal.GetLastPInvokeError()})");
        }
        // KILL_ON_JOB_CLOSE: closing the job handle kills anything still in it.
        _job.Dispose();
        _port.Dispose();
        _limit.TrySetCanceled();
    }

    private void Monitor()
    {
        try
        {
            MonitorLoop();
        }
        catch (ObjectDisposedException)
        {
            // Dispose gave up waiting and closed the handles; nothing is left to watch. An escaping
            // exception on this thread would end the whole process.
            Trace.TraceInformation("job monitor stopped: handles disposed");
        }
    }

    private void MonitorLoop()
    {
        while (true)
        {
            if (!NativeMethods.GetQueuedCompletionStatus(_port, out var message, out var key, out _, NativeMethods.Infinite))
            {
                Trace.TraceWarning($"job monitor wait failed (error {Marshal.GetLastPInvokeError()})");
                return;
            }
            if (key == StopKey)
            {
                return;
            }
            if (key != JobKey)
            {
                continue;
            }
            CommandTermination? tripped = message switch
            {
                NativeMethods.JobMsgActiveProcessLimit => CommandTermination.ProcessLimit,
                NativeMethods.JobMsgJobMemoryLimit or NativeMethods.JobMsgProcessMemoryLimit => CommandTermination.MemoryLimit,
                _ => null,
            };
            if (tripped is { } limit && _limit.TrySetResult(limit))
            {
                // LTP-064: record the cause first, then kill the tree so the exit is attributed to it.
                NativeMethods.TerminateJobObject(_job, 1);
            }
        }
    }

    private static void Check(bool ok, string what)
    {
        if (!ok)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), what + " failed");
        }
    }
}

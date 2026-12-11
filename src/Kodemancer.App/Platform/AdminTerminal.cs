using System.Runtime.InteropServices;
using Kodemancer.Hosting;
using Kodemancer.Presentation.Shell;

namespace Kodemancer.App.Platform;

/// <summary>
/// M3-11 (owner option c after M3-01b): "Open administrator terminal". Starts
/// <c>%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe -NoLogo -NoProfile -NoExit -EncodedCommand &lt;bootstrap&gt;</c>
/// through <c>ShellExecuteExW</c> with the <c>runas</c> verb, so Windows asks the user (UAC) and the new window, not this
/// process, runs as administrator. The bootstrap (<see cref="AdminTerminalBootstrap"/>) only prints a guidance line; no command
/// travels here and nothing is typed at the prompt. The app process never elevates and never runs the command. A No to Windows'
/// prompt (<c>ERROR_CANCELLED</c>) is a quiet no-op; any other failure is a coded result, never an exception.
/// </summary>
internal sealed partial class AdminTerminal(Func<nint> owner) : IAdminTerminal
{
    private const uint SeeMaskFlagNoUi = 0x00000400; // Kodemancer says what failed, in words, instead of a system dialog
    private const int SwShowNormal = 1;
    private const int ErrorCancelled = 1223;

    public unsafe AdminTerminalResult Open()
    {
        var file = AdminTerminalBootstrap.PowerShellPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var arguments = AdminTerminalBootstrap.Arguments();
        fixed (char* verb = "runas")
        fixed (char* path = file)
        fixed (char* parameters = arguments)
        {
            var info = new ShellExecuteInfo
            {
                Size = sizeof(ShellExecuteInfo),
                Mask = SeeMaskFlagNoUi,
                Window = owner(),
                Verb = verb,
                File = path,
                Parameters = parameters,
                Show = SwShowNormal,
            };
            if (ShellExecuteEx(&info))
                return AdminTerminalResult.Opened;
            var error = Marshal.GetLastPInvokeError();
            return error == ErrorCancelled
                ? AdminTerminalResult.Cancelled
                : AdminTerminalResult.Failed($"ShellExecuteEx could not start {file} (error {error}: {Marshal.GetPInvokeErrorMessage(error)})");
        }
    }

    /// <summary><c>SHELLEXECUTEINFOW</c>; strings are pinned by the caller for the call's length.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ShellExecuteInfo
    {
        public int Size;
        public uint Mask;
        public nint Window;
        public char* Verb;
        public char* File;
        public char* Parameters;
        public char* Directory;
        public int Show;
        public nint InstApp;
        public nint IdList;
        public char* Class;
        public nint ClassKey;
        public uint HotKey;
        public nint IconOrMonitor;
        public nint Process;
    }

    [LibraryImport("shell32.dll", EntryPoint = "ShellExecuteExW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool ShellExecuteEx(ShellExecuteInfo* info);
}

/// <summary>M3-11: the UI scenes' terminal: nothing opens and Windows asks nothing (a runner cannot answer UAC).</summary>
internal sealed class SceneAdminTerminal : IAdminTerminal
{
    public AdminTerminalResult Open() => AdminTerminalResult.Cancelled;
}

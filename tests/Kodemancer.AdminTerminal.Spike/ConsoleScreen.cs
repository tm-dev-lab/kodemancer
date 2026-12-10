using System.Runtime.InteropServices;

namespace Kodemancer.AdminTerminal.Spike;

/// <summary>
/// M3-01b spike: reads another process's console screen (rows 0 to the cursor), independent of PSReadLine, as a
/// second witness of what the user sees at the prompt. Detaches the test host from its own console first.
/// </summary>
internal static partial class ConsoleScreen
{
    /// <summary>Returns the rows, each at full buffer width (so wrapped text joins back without the row breaks).</summary>
    public static string[] Read(int processId)
    {
        FreeConsole();
        if (!AttachConsole((uint)processId)) return [$"AttachConsole failed: {Marshal.GetLastPInvokeError()}"];
        try
        {
            var handle = CreateFileW("CONOUT$", 0xC0000000, 3, 0, 3, 0, 0);
            if (handle == -1) return [$"CONOUT$ failed: {Marshal.GetLastPInvokeError()}"];
            try
            {
                if (!GetConsoleScreenBufferInfo(handle, out var info)) return [$"GetConsoleScreenBufferInfo failed: {Marshal.GetLastPInvokeError()}"];
                var rows = new List<string>();
                var row = new char[info.SizeX];
                for (var y = 0; y <= info.CursorY; y++)
                {
                    ReadConsoleOutputCharacterW(handle, row, (uint)row.Length, (uint)(y << 16), out var read);
                    rows.Add(new string(row, 0, (int)read));
                }
                return [.. rows];
            }
            finally { CloseHandle(handle); }
        }
        finally { FreeConsole(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenBufferInfo
    {
        public short SizeX, SizeY, CursorX, CursorY;
        public ushort Attributes;
        public short Left, Top, Right, Bottom, MaxX, MaxY;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FreeConsole();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleScreenBufferInfo(nint handle, out ScreenBufferInfo info);

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadConsoleOutputCharacterW(nint handle, [Out] char[] buffer, uint length, uint coord, out uint read);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
}

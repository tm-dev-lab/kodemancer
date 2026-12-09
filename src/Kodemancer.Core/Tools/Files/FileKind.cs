using System.Runtime.InteropServices;

namespace Kodemancer.Core.Tools.Files;

public enum EntryKind
{
    Missing,
    Regular,
    Directory,
    Link,
    Other,
}

/// <summary>
/// What a path names, without following a final link and without opening it, so FIFOs, sockets
/// and devices are refused at once instead of blocking (LTP-043).
/// </summary>
public static class FileKind
{
    private const int TypeMask = 0xF000;
    private const int RegularType = 0x8000;
    private const int DirectoryType = 0x4000;
    private const int LinkType = 0xA000;
    private const int StatBufferSize = 512;

    public static EntryKind Of(string path)
    {
        FileSystemInfo info = new FileInfo(path);
        if (info.LinkTarget is not null)
        {
            return EntryKind.Link;
        }
        if (Directory.Exists(path))
        {
            return EntryKind.Directory;
        }
        if (!info.Exists)
        {
            return EntryKind.Missing;
        }
        if (OperatingSystem.IsWindows())
        {
            // LTP-043 Windows note: reparse points and devices are not plain files.
            return (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0
                ? EntryKind.Other
                : EntryKind.Regular;
        }
        return FromUnixMode(UnixMode(path));
    }

    /// <summary>
    /// Maps an <c>st_mode</c> to a kind. An unknown mode fails closed as <see cref="EntryKind.Other"/>,
    /// so an entry that might be a FIFO is never opened in blocking mode (LTP-043).
    /// </summary>
    public static EntryKind FromUnixMode(int? mode) => mode switch
    {
        int m when (m & TypeMask) == RegularType => EntryKind.Regular,
        int m when (m & TypeMask) == DirectoryType => EntryKind.Directory,
        int m when (m & TypeMask) == LinkType => EntryKind.Link,
        _ => EntryKind.Other,
    };

    /// <summary>Target of a link or junction at <paramref name="path"/>; null when it is not a link.</summary>
    public static string? LinkTarget(string path)
    {
        try
        {
            return new FileInfo(path).LinkTarget;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// <c>st_mode</c> of <paramref name="path"/> without following a final link; null on Windows or
    /// when it cannot be determined. The first source is the .NET runtime's own
    /// <c>SystemNative_LStat</c>, whose <c>FileStatus</c> layout (Flags, then Mode) is fixed by .NET
    /// on every Unix and architecture, so no libc struct offsets are involved. The fallback is libc
    /// <c>lstat</c> with the right symbol and offset per platform (macOS x64 needs <c>lstat$INODE64</c>).
    /// </summary>
    public static int? UnixMode(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }
        var utf8 = System.Text.Encoding.UTF8.GetBytes(path + "\0");
        var buffer = new byte[StatBufferSize];
        if (TryNative(() => SystemNativeLStat(utf8, buffer)) == 0)
        {
            return BitConverter.ToInt32(buffer, 4);
        }
        var arch = RuntimeInformation.ProcessArchitecture;
        Array.Clear(buffer);
        if (OperatingSystem.IsLinux())
        {
            var offset = arch switch
            {
                Architecture.X64 => 24,
                Architecture.Arm64 => 16,
                _ => -1,
            };
            return offset >= 0 && TryNative(() => LibcLStat(utf8, buffer)) == 0 ? BitConverter.ToInt32(buffer, offset) : null;
        }
        if (OperatingSystem.IsMacOS())
        {
            // st_mode follows a 4-byte st_dev in the 64-bit-inode struct; x64 must ask for it by name.
            var rc = arch == Architecture.X64
                ? TryNative(() => LibcLStatInode64(utf8, buffer))
                : TryNative(() => LibcLStat(utf8, buffer));
            return rc == 0 ? BitConverter.ToUInt16(buffer, 4) : null;
        }
        return null;
    }

    private static int TryNative(Func<int> call)
    {
        try
        {
            return call();
        }
        catch (EntryPointNotFoundException)
        {
            return -1;
        }
        catch (DllNotFoundException)
        {
            return -1;
        }
    }

    [DllImport("libSystem.Native", EntryPoint = "SystemNative_LStat")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int SystemNativeLStat(byte[] utf8Path, [Out] byte[] buffer);

    [DllImport("libc", EntryPoint = "lstat")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int LibcLStat(byte[] utf8Path, [Out] byte[] buffer);

    [DllImport("libc", EntryPoint = "lstat$INODE64")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int LibcLStatInode64(byte[] utf8Path, [Out] byte[] buffer);
}

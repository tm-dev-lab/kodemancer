using System.Diagnostics;
using Kodemancer.Core.Tools.Files;

namespace Kodemancer.Core.Tests.Tools.Files;

public sealed class FileKindTests
{
    [Fact]
    public void Of_RegularFileAndDirectory_AreDefinite_LTP043()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "x");
        Assert.Equal(EntryKind.Regular, FileKind.Of(ws.PathOf("a.txt")));
        Assert.Equal(EntryKind.Directory, FileKind.Of(ws.Root));
        Assert.Equal(EntryKind.Missing, FileKind.Of(ws.PathOf("nope")));
    }

    [Fact]
    public void UnixMode_OnUnix_IsDeterminedNotTheFallback_LTP043()
    {
        using var ws = new TempWorkspace();
        ws.Write("a.txt", "x");
        if (OperatingSystem.IsWindows())
        {
            // Windows classifies by attributes; there is no st_mode and no fallback path.
            Assert.Null(FileKind.UnixMode(ws.PathOf("a.txt")));
            return;
        }
        var mode = FileKind.UnixMode(ws.PathOf("a.txt"));
        Assert.NotNull(mode);
        Assert.Equal(0x8000, mode.Value & 0xF000);
        Assert.Equal(0x4000, FileKind.UnixMode(ws.Root)!.Value & 0xF000);
    }

    [Fact]
    public async Task UnixMode_Fifo_IsDeterminedAsFifo_LTP043()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        using var ws = new TempWorkspace();
        using (var p = Process.Start("mkfifo", ws.PathOf("pipe")))
        {
            await p.WaitForExitAsync();
        }
        Assert.Equal(0x1000, FileKind.UnixMode(ws.PathOf("pipe"))!.Value & 0xF000);
        Assert.Equal(EntryKind.Other, FileKind.Of(ws.PathOf("pipe")));
    }

    [Fact]
    public void FromUnixMode_UnknownMode_FailsClosed_LTP043()
    {
        Assert.Equal(EntryKind.Other, FileKind.FromUnixMode(null));
        Assert.Equal(EntryKind.Other, FileKind.FromUnixMode(0x1000));
        Assert.Equal(EntryKind.Regular, FileKind.FromUnixMode(0x81A4));
        Assert.Equal(EntryKind.Directory, FileKind.FromUnixMode(0x41ED));
        Assert.Equal(EntryKind.Link, FileKind.FromUnixMode(0xA1FF));
    }
}

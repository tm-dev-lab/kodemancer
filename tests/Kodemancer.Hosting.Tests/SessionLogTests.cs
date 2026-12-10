using System.Text.Json;
using Kodemancer.Core.Delivery;

namespace Kodemancer.Hosting.Tests;

/// <summary>Moved from the CLI by M3-02: the redacted JSONL session logs (LTP-077) and where delivery logs land.</summary>
public class SessionLogTests
{
    [Fact]
    public void Format_RedactsStringsAndKeepsTheShape()
    {
        var line = SessionLog.Format("tool_call", [("args", "token=" + HostingSandbox.FakeKey), ("step", 2), ("names", new[] { HostingSandbox.FakeKey })], DateTimeOffset.UnixEpoch);

        var root = JsonDocument.Parse(line).RootElement;
        Assert.Equal("tool_call", root.GetProperty("type").GetString());
        Assert.Equal(2, root.GetProperty("step").GetInt32());
        Assert.DoesNotContain(HostingSandbox.FakeKey, line, StringComparison.Ordinal);
        Assert.StartsWith("1970-01-01", root.GetProperty("ts").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void SessionLogCreate_OnUnix_FileIsOwnerOnly()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows keeps the per-user folder's default ACL
        }
        using var box = new HostingSandbox();
        using var log = SessionLog.Create(Path.Combine(box.Root, "sessions"));

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(log.Path!));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(Path.Combine(box.Root, "sessions")));
    }

    [Fact]
    public void SessionLogs_For_WritesTheGitIgnoreFirst_AndNoLogWithoutIt()
    {
        using var box = new HostingSandbox();
        var paths = new DeliveryPaths(box.Repo);
        using (var log = SessionLogs.For(paths, "S1", "T1"))
        {
            Assert.NotNull(log.Path);
            Assert.True(File.Exists(paths.GitIgnore));
        }
        File.Delete(paths.GitIgnore);
        Directory.Delete(Path.Combine(paths.Root, "logs"), recursive: true);
        Directory.CreateDirectory(paths.GitIgnore);

        using var disabled = SessionLogs.For(paths, "S1", "T1");

        Assert.Null(disabled.Path);
        Assert.False(Directory.Exists(Path.Combine(paths.Root, "logs")));
    }
}

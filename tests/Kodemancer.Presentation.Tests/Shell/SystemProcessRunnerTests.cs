using Kodemancer.Hosting.Processes;
using Kodemancer.Presentation.Shell;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

public sealed class SystemProcessRunnerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("km-runner-").FullName;

    /// <summary>DLV-087: exactly the six redirect variables go, whatever their case; Git's config and the identity stay.</summary>
    [Fact]
    public void Prepare_RemovesTheRepositoryRedirectsOnly_DLV087()
    {
        var source = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GIT_DIR"] = "/x/.git", ["GIT_WORK_TREE"] = "/x", ["GIT_INDEX_FILE"] = "/x/index", ["GIT_COMMON_DIR"] = "/x",
            ["GIT_OBJECT_DIRECTORY"] = "/x/objects", ["GIT_NAMESPACE"] = "ns", ["git_dir"] = "/y/.git",
            ["GIT_CONFIG_GLOBAL"] = "/home/me/.gitconfig", ["GIT_CONFIG_NOSYSTEM"] = "1", ["GIT_AUTHOR_NAME"] = "Me", ["PATH"] = "/bin",
        };
        var target = new Dictionary<string, string?>(StringComparer.Ordinal) { ["LEFTOVER"] = "1" };

        SystemProcessRunner.Prepare(target, source);

        Assert.Equal(
            ["GIT_AUTHOR_NAME", "GIT_CONFIG_GLOBAL", "GIT_CONFIG_NOSYSTEM", "GIT_EDITOR", "GIT_PAGER", "GIT_TERMINAL_PROMPT", "PATH"],
            target.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("/home/me/.gitconfig", target["GIT_CONFIG_GLOBAL"]);
    }

    [Fact]
    public void Prepare_InheritedEnvironment_LosesTheRedirectsToo()
    {
        var inherited = new Dictionary<string, string?>(StringComparer.Ordinal) { ["GIT_DIR"] = "/x/.git", ["HOME"] = "/home/me" };

        SystemProcessRunner.Prepare(inherited, source: null);

        Assert.False(inherited.ContainsKey("GIT_DIR"));
        Assert.Equal("/home/me", inherited["HOME"]);
    }

    /// <summary>A child that cannot finish before the runner waits on it (killed by the runner).</summary>
    private static (string Program, string[] Args) Sleeper() =>
        OperatingSystem.IsWindows() ? ("ping", ["-n", "60", "127.0.0.1"]) : ("sleep", ["60"]);

    [Fact]
    public async Task RunAsync_CallerCanceled_IsCanceledNotATimeout()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var (program, args) = Sleeper();

        var run = await new SystemProcessRunner().RunAsync(program, args, _dir, cancel.Token);

        Assert.Equal((-1, ProcessEnd.Canceled), (run!.ExitCode, run.End));
        AssertFolderFree();
    }

    [Fact]
    public async Task RunAsync_PastTheLimit_IsTimedOut()
    {
        var (program, args) = Sleeper();

        var run = await new SystemProcessRunner(TimeSpan.FromMilliseconds(200)).RunAsync(program, args, _dir, default);

        Assert.Equal((-1, ProcessEnd.TimedOut), (run!.ExitCode, run.End));
        Assert.Contains("did not finish within", run.Output, StringComparison.Ordinal);
        AssertFolderFree();
    }

    /// <summary>
    /// M3-40: the killed process is gone when the runner returns, so its working folder can be deleted at once, with no
    /// retry (on Windows a process that is still dying holds its working directory open).
    /// </summary>
    private void AssertFolderFree() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task RunAsync_ProgramMissing_IsNull() =>
        Assert.Null(await new SystemProcessRunner().RunAsync("km-no-such-program-" + Guid.NewGuid().ToString("N"), [], _dir, default));

    public void Dispose() => TempTree.Delete(_dir);
}

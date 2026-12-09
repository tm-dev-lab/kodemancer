using Kodemancer.Core.Tools.Files;
using Xunit.Abstractions;

namespace Kodemancer.Core.Tests.Tools.Files;

public sealed class ShortNamesTests(ITestOutputHelper output)
{
    /// <summary>Fake resolver: <c>GIT~1</c> names <c>.git</c>; other entries resolve to themselves when they exist.</summary>
    private static string? FakeLongPath(string path)
    {
        var name = Path.GetFileName(path);
        if (string.Equals(name, "GIT~1", StringComparison.OrdinalIgnoreCase))
        {
            var dir = Path.GetDirectoryName(path)!;
            var real = Path.Combine(dir, ".git");
            return Directory.Exists(real) ? real : null;
        }
        return Path.Exists(path) ? path : null;
    }

    [Fact]
    public void Expand_ExistingShortAlias_IsExpandedAndReported_LTP041()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf(".git/hooks"));
        var e = ShortNames.Expand(ws.Root, "GIT~1/hooks/pre-commit", FakeLongPath);
        Assert.Equal("GIT~1", e.Alias);
        Assert.Equal(".git/hooks/pre-commit", e.LongRelative);
        Assert.True(PathRules.HasGitComponent(e.LongRelative));
    }

    [Fact]
    public void Expand_LongNamesAndMissingTail_AreKeptWithoutAlias_LTP041()
    {
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf("src"));
        var e = ShortNames.Expand(ws.Root, "src/new/GIT~1.txt", FakeLongPath);
        Assert.Null(e.Alias);
        Assert.Equal("src/new/GIT~1.txt", e.LongRelative);
        Assert.Equal(".", ShortNames.Expand(ws.Root, ".", FakeLongPath).LongRelative);
    }

    [Fact]
    public void Expand_ResolverCannotTell_FailsClosed_LTP041()
    {
        using var ws = new TempWorkspace();
        Assert.Throws<IOException>(() => ShortNames.Expand(ws.Root, "a", _ => throw new IOException("no")));
    }

    /// <summary>Windows only (runs in CI on windows-latest); returns early with a note elsewhere or when 8.3 names are off.</summary>
    [Fact]
    public async Task WriteFile_ThroughGitShortName_IsRefused_LTP040_LTP041()
    {
        if (!OperatingSystem.IsWindows())
        {
            output.WriteLine("skipped: 8.3 short names exist only on Windows");
            return;
        }
        using var ws = new TempWorkspace();
        Directory.CreateDirectory(ws.PathOf(".git/hooks"));
        var shortPath = ShortNames.WindowsShortPath(ws.PathOf(".git"));
        var shortName = shortPath is null ? null : Path.GetFileName(Path.TrimEndingDirectorySeparator(shortPath));
        if (shortName is null || string.Equals(shortName, ".git", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("skipped: 8.3 short names are disabled on this volume (GetShortPathName returned the long name)");
            return;
        }
        var raw = shortName + "/hooks/x";
        Assert.Equal("GIT~1", shortName, ignoreCase: true);
        Assert.False(ws.Context.Sandbox.ResolveForWrite(raw).IsSuccess);
        var r = await ws.Run("write_file", new { path = raw, content = "echo pwned" });
        Assert.True(r.IsError, r.Content);
        Assert.False(File.Exists(ws.PathOf(".git/hooks/x")));
    }
}

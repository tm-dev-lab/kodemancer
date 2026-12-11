using System.Text;
using Kodemancer.Core.Tools.Commands;

namespace Kodemancer.Core.Tests.Tools.Commands;

public sealed class CommandOutputTests
{
    private static readonly ResourceLimits Limits = new(1024 * ResourceLimits.MiB, 1024);

    private static CommandResult Result(CommandTermination t, string stdout = "", string stderr = "", int? code = 0, double seconds = 1) => new()
    {
        Termination = t,
        ExitCode = code,
        Stdout = stdout,
        Stderr = stderr,
        Duration = TimeSpan.FromSeconds(seconds),
        Timeout = TimeSpan.FromSeconds(300),
        Limits = Limits,
    };

    [Fact]
    public void HeadTailBuffer_SmallInput_IsKeptWhole_LTP061()
    {
        var b = new HeadTailBuffer(64);
        b.Append("hello"u8);
        b.Append(" world"u8);
        Assert.Equal("hello world", b.ToText());
        Assert.Equal(11, b.TotalBytes);
    }

    [Fact]
    public void HeadTailBuffer_LargeInput_KeepsQuarterHeadAndTail_LTP061()
    {
        var b = new HeadTailBuffer(40);
        var data = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(0, 100).Select(i => (char)('a' + (i % 26)))));
        foreach (var chunk in data.Chunk(7))
        {
            b.Append(chunk);
        }
        var text = b.ToText();
        Assert.StartsWith("abcdefghij\n[… 60 bytes omitted …]\n", text, StringComparison.Ordinal);
        Assert.EndsWith(Encoding.ASCII.GetString(data, 70, 30), text, StringComparison.Ordinal);
        Assert.Equal(100, b.TotalBytes);
    }

    [Fact]
    public void HeadTailBuffer_CutsOnUtf8Boundaries_AndDecodesInvalidBytesLossily_LTP061()
    {
        var b = new HeadTailBuffer(16);
        b.Append(Encoding.UTF8.GetBytes("aaaé" + new string('x', 30) + "€€€€z"));
        var text = b.ToText();
        Assert.StartsWith("aaa\n[…", text, StringComparison.Ordinal);
        Assert.EndsWith("\n€€€z", text, StringComparison.Ordinal);
        Assert.DoesNotContain('�', text);
        var invalid = new HeadTailBuffer(64);
        invalid.Append([0x61, 0xFF, 0x62]);
        // M3-22a: a line that is not UTF-8 is read with the console's code page where one is known (Windows), else lossily.
        Assert.Equal(ConsoleText.Fallback is { } oem ? oem.GetString([0x61, 0xFF, 0x62]) : "a�b", invalid.ToText());
    }

    [Fact]
    public void ProgressTracker_OnlyCompleteShortCleanLines_LTP065()
    {
        var p = new ProgressTracker();
        p.Feed(0, "partial"u8);
        Assert.Null(p.LastLine);
        p.Feed(0, " line\n\x1b[32mgreen\x1b[0m\r"u8);
        Assert.Equal("green", p.LastLine);
        p.Feed(1, "err\n"u8);
        Assert.Equal("err", p.LastLine);
        p.Feed(0, Encoding.ASCII.GetBytes(new string('s', ProgressTracker.MaxLineBytes + 10) + "\n"));
        Assert.Equal("err", p.LastLine);
        p.Feed(0, "   \n\t\n"u8);
        Assert.Equal("err", p.LastLine);
    }

    [Fact]
    public void Format_Exited_ShowsExitStdoutAndStderr_LTP061()
    {
        Assert.Equal("exit: 0\nout", CommandOutputFormatter.Format(Result(CommandTermination.Exited, "out")));
        Assert.Equal("exit: 2\nout\nstderr:\nbad", CommandOutputFormatter.Format(Result(CommandTermination.Exited, "out", "bad", 2)));
    }

    [Fact]
    public void Format_LargeBody_ReducedToHeadAndTail_LTP061()
    {
        var body = new string('h', 20_000) + new string('m', 60_000) + new string('t', 40_000);
        var text = CommandOutputFormatter.Format(Result(CommandTermination.Exited, body));
        Assert.Contains("[… ", text, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(text) < 66 * 1024);
        Assert.EndsWith(new string('t', 40_000), text, StringComparison.Ordinal);
    }

    [Fact]
    public void Format_Timeout_KeepsTailFromLineBoundaryAndGuidance_LTP059()
    {
        var lines = string.Join('\n', Enumerable.Range(0, 3000).Select(i => $"line {i:D5}"));
        var text = CommandOutputFormatter.Format(Result(CommandTermination.TimedOut, lines, code: null, seconds: 300));
        Assert.StartsWith("exit: timeout (300 s)\n[… ", text, StringComparison.Ordinal);
        var afterMarker = text.Split('\n')[2];
        Assert.Matches(@"^line \d{5}$", afterMarker);
        Assert.Contains("line 02999", text, StringComparison.Ordinal);
        Assert.EndsWith(CommandOutputFormatter.TimeoutGuidance, text, StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(text) < 13 * 1024);
    }

    [Fact]
    public void Format_PastHalfTheLimit_GetsLongCommandNote_LTP060()
    {
        Assert.DoesNotContain("near the limit", CommandOutputFormatter.Format(Result(CommandTermination.Exited, "x", seconds: 150)), StringComparison.Ordinal);
        Assert.EndsWith("[ran for 151 s, near the limit of 300 s; avoid repeating it without need]",
            CommandOutputFormatter.Format(Result(CommandTermination.Exited, "x", seconds: 151)), StringComparison.Ordinal);
    }

    [Fact]
    public void Format_LimitKill_EndsWithLimitNameValueAndGuidance_LTP064()
    {
        var proc = CommandOutputFormatter.Format(Result(CommandTermination.ProcessLimit, "x", code: 1) with { LimitEvidence = LimitEvidence.JobNotification });
        Assert.StartsWith("exit: killed (process limit)", proc, StringComparison.Ordinal);
        Assert.EndsWith("(1024 processes): use fewer parallel workers or fix the runaway recursion that spawns processes; do not repeat the same command]", proc, StringComparison.Ordinal);
        var mem = CommandOutputFormatter.Format(Result(CommandTermination.MemoryLimit, "", "MemoryError", 1) with { LimitEvidence = LimitEvidence.OutputMarkers });
        Assert.StartsWith("exit: 1\n", mem, StringComparison.Ordinal);
        Assert.Contains("memory limit (1024 MiB)", mem, StringComparison.Ordinal);
        Assert.EndsWith("do not repeat the same command]", mem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("bash: fork: retry: Resource temporarily unavailable", CommandTermination.ProcessLimit)]
    [InlineData("java.lang.OutOfMemoryError: unable to create new native thread", CommandTermination.ProcessLimit)]
    [InlineData("spawn failed: EAGAIN", CommandTermination.ProcessLimit)]
    [InlineData("fork failed then out of memory", CommandTermination.ProcessLimit)]
    [InlineData("Traceback...\nMemoryError", CommandTermination.MemoryLimit)]
    [InlineData("terminate called after throwing an instance of 'std::bad_alloc'", CommandTermination.MemoryLimit)]
    [InlineData("Unhandled exception. System.OutOfMemoryException", CommandTermination.MemoryLimit)]
    [InlineData("Not enough quota is available to process this command.", CommandTermination.MemoryLimit)]
    public void LimitMarkers_Classify_ProcessBeforeMemory_LTP064(string output, CommandTermination expected)
    {
        Assert.Equal(expected, LimitMarkers.Classify(output));
    }

    [Fact]
    public void LimitMarkers_OrdinaryFailure_IsNoLimit_LTP064()
    {
        Assert.Null(LimitMarkers.Classify("AssertionError: expected 1, got 2\nEAGAIN while reading socket"));
    }
}

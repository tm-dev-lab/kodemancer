using System.Text;
using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Watch;

namespace Kodemancer.Presentation.Tests.Watch;

/// <summary>M3-09: the incremental spend tail against the whole-file read it replaces on the live path.</summary>
public sealed class SpendTailTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Directory.CreateTempSubdirectory("km-tail-").FullName;

    private string File1 => Path.Combine(_dir, "012.spend.jsonl");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static SpendEntry Entry(string? task, string model, decimal usd, long tokens = 1000) =>
        new(Now, "012", task, "executor", "openai", model, tokens, tokens / 10, usd);

    private void Append(SpendEntry e) => Assert.True(SpendLog.Append(File1, e).IsSuccess);

    /// <summary>One line exactly as <see cref="SpendLog.Append"/> writes it, newline included.</summary>
    private byte[] LineOf(SpendEntry e)
    {
        var scratch = Path.Combine(_dir, "line.jsonl");
        File.Delete(scratch);
        Assert.True(SpendLog.Append(scratch, e).IsSuccess);
        return File.ReadAllBytes(scratch);
    }

    private void Raw(string text) => File.AppendAllText(File1, text, new UTF8Encoding(false));

    [Fact]
    public void Read_MissingFile_IsZeroAndUnchanged()
    {
        var read = new SpendTail(File1).Read().Value;

        Assert.Equal((0m, 0, false), (read.Summary.Spec.Usd, read.Summary.SkippedLines, read.Changed));
    }

    [Fact]
    public void Read_AppendedLines_AddsOnlyTheNewOnesAndMatchesTheWholeRead()
    {
        var tail = new SpendTail(File1);
        Append(Entry("T01", "gpt-5", 0.70m));
        Assert.Equal(0.70m, tail.Read().Value.Summary.Spec.Usd);

        Append(Entry("T02", "gpt-5", 0.41m));
        Append(Entry(null, "claude-opus-4-5", 2.05m));
        var read = tail.Read().Value;

        var whole = SpendLog.Read(File1).Value;
        Assert.True(read.Changed);
        Assert.Equal(whole.Spec, read.Summary.Spec);
        Assert.Equal(whole.PerTask.OrderBy(p => p.Key), read.Summary.PerTask.OrderBy(p => p.Key));
        Assert.Equal(whole.PerModel.OrderBy(p => p.Key), read.Summary.PerModel.OrderBy(p => p.Key));
    }

    [Fact]
    public void Read_NothingNew_IsUnchanged()
    {
        var tail = new SpendTail(File1);
        Append(Entry("T01", "gpt-5", 0.70m));
        tail.Read();

        Assert.False(tail.Read().Value.Changed);
    }

    [Fact]
    public void Read_PartialLastLine_IsHeldUntilItsNewlineArrives()
    {
        var tail = new SpendTail(File1);
        Append(Entry("T01", "gpt-5", 0.70m));
        var line = System.Text.Json.JsonSerializer.Serialize(Entry("T02", "gpt-5", 0.41m), DeliveryJson.Line);
        Raw(line[..20]);

        var held = tail.Read().Value;
        Assert.Equal((0.70m, 0), (held.Summary.Spec.Usd, held.Summary.SkippedLines)); // not counted, not skipped

        Raw(line[20..] + "\n");
        var done = tail.Read().Value;
        Assert.Equal((1.11m, 0), (done.Summary.Spec.Usd, done.Summary.SkippedLines));
    }

    [Fact]
    public void Read_LineCutByACrash_IsCountedAsSkippedNeverDropped()
    {
        var tail = new SpendTail(File1);
        Append(Entry("T01", "gpt-5", 0.70m));
        Raw("{\"timestamp\":\"2026-12-10T10:0"); // the crash
        tail.Read();
        Append(Entry("T02", "gpt-5", 0.41m)); // the next append starts on a fresh line

        var read = tail.Read().Value;

        Assert.Equal((1.11m, 1), (read.Summary.Spec.Usd, read.Summary.SkippedLines));
        Assert.Equal(SpendLog.Read(File1).Value.SkippedLines, read.Summary.SkippedLines);
    }

    [Fact]
    public void Read_TruncatedFile_StartsOver()
    {
        var tail = new SpendTail(File1);
        Append(Entry("T01", "gpt-5", 0.70m));
        Append(Entry("T02", "gpt-5", 0.41m));
        tail.Read();

        File.WriteAllText(File1, string.Empty);
        Append(Entry("T03", "gpt-5", 1.52m));
        var read = tail.Read().Value;

        Assert.True(read.Changed);
        Assert.Equal((1.52m, 1), (read.Summary.Spec.Usd, read.Summary.Spec.Calls));
    }

    [Fact]
    public void Read_RotatedFileOfTheSameLength_StartsOver()
    {
        var tail = new SpendTail(File1);
        Append(Entry("T01", "gpt-5", 0.70m));
        tail.Read();

        File.Delete(File1);
        Append(Entry("T09", "gpt-5", 0.90m)); // same length, other content
        Append(Entry("T10", "gpt-5", 0.10m));
        var read = tail.Read().Value;

        Assert.Equal((1.00m, 2), (read.Summary.Spec.Usd, read.Summary.Spec.Calls));
        Assert.Equal(0m, read.Summary.ForTask("T01").Usd);
    }

    [Fact]
    public void Read_FileRemoved_IsZeroAndChanged()
    {
        var tail = new SpendTail(File1);
        Append(Entry("T01", "gpt-5", 0.70m));
        tail.Read();
        File.Delete(File1);

        var read = tail.Read().Value;

        Assert.Equal((0m, true), (read.Summary.Spec.Usd, read.Changed));
    }

    /// <summary>Review round 1: a model name with a multi-byte character cut between two reads is read whole, not mangled.</summary>
    [Fact]
    public void Read_Utf8CharacterSplitAcrossTwoReads_IsReadWhole()
    {
        var tail = new SpendTail(File1);
        // The app escapes non-ASCII; another writer (or a hand edit) may not: the raw UTF-8 bytes are what is tested.
        var json = Encoding.UTF8.GetString(LineOf(Entry("T01", "modèle", 0.70m)));
        var bytes = Encoding.UTF8.GetBytes(json.Replace("\\u00E8", "è", StringComparison.OrdinalIgnoreCase));
        var cut = Array.IndexOf(bytes, (byte)0xC3) + 1; // inside "è": its first byte written, its second not yet
        Assert.True(cut > 0);
        using (var fs = new FileStream(File1, FileMode.Append))
            fs.Write(bytes, 0, cut);
        Assert.Equal(0m, tail.Read().Value.Summary.Spec.Usd);

        using (var fs = new FileStream(File1, FileMode.Append))
            fs.Write(bytes, cut, bytes.Length - cut);
        var read = tail.Read().Value;

        Assert.Equal((0.70m, 0), (read.Summary.Spec.Usd, read.Summary.SkippedLines));
        Assert.Equal(["modèle"], read.Summary.PerModel.Keys);
    }

    /// <summary>Review round 1: a log edited on Windows (CRLF line ends) is read line by line, nothing skipped.</summary>
    [Fact]
    public void Read_CrlfLineEnds_ReadsEveryLine()
    {
        var tail = new SpendTail(File1);
        var json = Encoding.UTF8.GetString(LineOf(Entry("T01", "gpt-5", 0.70m))).TrimEnd('\n');
        Raw(json + "\r\n" + json + "\r\n");

        var read = tail.Read().Value;

        Assert.Equal((1.40m, 2, 0), (read.Summary.Spec.Usd, read.Summary.Spec.Calls, read.Summary.SkippedLines));
    }

    /// <summary>Review round 1: no state folder yet (a new project) is zero spend, not an unreadable log.</summary>
    [Fact]
    public void Read_MissingDirectory_IsZeroNotAnError()
    {
        var tail = new SpendTail(Path.Combine(_dir, "no-such-folder", "state", "012.spend.jsonl"));

        var read = tail.Read();

        Assert.True(read.IsSuccess);
        Assert.Equal((0m, false), (read.Value.Summary.Spec.Usd, read.Value.Changed));
    }

    /// <summary>Review round 1: a failed read changes nothing; the next good read picks up every line since the last one.</summary>
    [Fact]
    public void Read_FailsThenRecovers_CountsEachLineOnce()
    {
        var failing = false;
        var tail = new SpendTail(File1, (p, o, h) => failing ? new DeliveryError(DeliveryCodes.FileBusy, "held") : SpendLog.ReadTail(p, o, h));
        Append(Entry("T01", "gpt-5", 0.70m));
        tail.Read();

        failing = true;
        Append(Entry("T02", "gpt-5", 0.30m));
        Assert.Equal(Presentation.PresentationCodes.SpendUnreadable, tail.Read().Error.Code);
        failing = false;
        var read = tail.Read().Value;

        Assert.Equal((1.00m, 2), (read.Summary.Spec.Usd, read.Summary.Spec.Calls));
    }
}

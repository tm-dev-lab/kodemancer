using Kodemancer.Core.Git;
using Kodemancer.Presentation.Review;

namespace Kodemancer.Presentation.Tests.Review;

/// <summary>M3-12: the diff model (files, hunks, unified and side-by-side rows, counts), bounded for huge and binary files.</summary>
public sealed class DiffBuilderTests
{
    private const string Patch =
        "diff --git a/src/a.ts b/src/a.ts\nindex 1..2 100644\n--- a/src/a.ts\n+++ b/src/a.ts\n" +
        "@@ -1,4 +1,5 @@\n keep one\n-old two\n-old three\n+new two\n+new three\n+new four\n keep five\n\\ No newline at end of file\n";

    [Fact]
    public void Parse_UnifiedPatch_NumbersBothSidesAndSkipsHeaders()
    {
        var rows = DiffBuilder.Parse(Patch);

        Assert.Equal([DiffRowKind.Hunk, DiffRowKind.Context, DiffRowKind.Removed, DiffRowKind.Removed, DiffRowKind.Added, DiffRowKind.Added,
            DiffRowKind.Added, DiffRowKind.Context], rows.Select(r => r.Kind));
        Assert.Equal("@@ -1,4 +1,5 @@", rows[0].Text);
        Assert.Equal(("1", "1", "keep one"), (rows[1].OldNumber, rows[1].NewNumber, rows[1].Text));
        Assert.Equal(("2", "", "-"), (rows[2].OldNumber, rows[2].NewNumber, rows[2].Sign));
        Assert.Equal(("", "4", "+", "new four"), (rows[6].OldNumber, rows[6].NewNumber, rows[6].Sign, rows[6].Text));
        Assert.Equal(("4", "5"), (rows[7].OldNumber, rows[7].NewNumber));
    }

    [Fact]
    public void Parse_CrLfAndHunkWithoutCount_Read()
    {
        var rows = DiffBuilder.Parse("@@ -3 +3 @@ title\r\n-a\r\n+b\r\n");

        Assert.Equal(("3", "a"), (rows[1].OldNumber, rows[1].Text));
        Assert.Equal(("3", "b"), (rows[2].NewNumber, rows[2].Text));
    }

    [Fact]
    public void Pair_RemovalsMeetTheAdditionsAfterThem_LongerSideRunsOnAgainstBlanks()
    {
        var side = DiffBuilder.Pair(DiffBuilder.Parse(Patch));

        Assert.Equal(6, side.Count); // hunk, keep, 2 pairs, 1 added alone, keep
        Assert.Equal((DiffRowKind.Removed, "old two", DiffRowKind.Added, "new two"), (side[2].LeftKind, side[2].LeftText, side[2].RightKind, side[2].RightText));
        Assert.Equal((DiffRowKind.Blank, "", DiffRowKind.Added, "4"), (side[4].LeftKind, side[4].LeftText, side[4].RightKind, side[4].RightNumber));
        Assert.Equal((DiffRowKind.Context, "5", "keep five"), (side[5].RightKind, side[5].RightNumber, side[5].RightText));
    }

    [Fact]
    public void File_BinaryOrTooLarge_IsNamedNotParsed()
    {
        var binary = DiffBuilder.File(new FileDiff("logo.png", null, "modified", 0, 0, true, ""));
        var huge = DiffBuilder.File(new FileDiff("data.csv", null, "added", DiffBuilder.MaxChangedLines + 1, 0, false, "@@ -0,0 +1 @@\n+x\n"));

        Assert.Equal((DiffFileShape.Binary, 0), (binary.Shape, binary.Unified.Count));
        Assert.Equal((DiffFileShape.TooLarge, 0), (huge.Shape, huge.Unified.Count));
        Assert.Equal(DiffBuilder.MaxChangedLines + 1, huge.Added);
    }

    [Fact]
    public void File_ModeChangeOnly_HasNoLines()
    {
        Assert.Equal(DiffFileShape.NoLines, DiffBuilder.File(new FileDiff("run.sh", null, "modified", 0, 0, false, "diff --git a/run.sh b/run.sh\nold mode 100644\nnew mode 100755\n")).Shape);
    }

    [Fact]
    public void Build_PastTheFileLimit_CountsTheRestAndHidesThePathsAsked()
    {
        var files = Enumerable.Range(0, DiffBuilder.MaxFiles + 2).Select(i => new FileDiff($"f{i:000}.txt", null, "added", 1, 0, false, "@@ -0,0 +1 @@\n+x\n"))
            .Append(new FileDiff(".kodemancer/specs/012/receipts/T03.json", null, "added", 40, 0, false, "")).ToList();

        var set = DiffBuilder.Build(files, p => p.StartsWith(".kodemancer/", StringComparison.Ordinal));

        Assert.Equal(DiffBuilder.MaxFiles, set.Files.Count);
        Assert.Equal(2, set.HiddenFiles);
        Assert.Equal(DiffBuilder.MaxFiles + 2, set.Added); // the hidden files still count; the receipt does not
    }

    [Fact]
    public void Parse_AVeryLongLine_IsCut()
    {
        var rows = DiffBuilder.Parse("@@ -0,0 +1 @@\n+" + new string('x', DiffBuilder.MaxLineLength + 500) + "\n");

        Assert.Equal(DiffBuilder.MaxLineLength + 1, rows[1].Text.Length);
        Assert.EndsWith("…", rows[1].Text, StringComparison.Ordinal);
    }
}

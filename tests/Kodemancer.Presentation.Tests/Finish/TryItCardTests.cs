using System.Runtime.InteropServices;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Review;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Presentation.Tests.Shell;
using Kodemancer.Testing.Fakes;
using static Kodemancer.Presentation.Tests.Finish.FinishReaderTests;

namespace Kodemancer.Presentation.Tests.Finish;

/// <summary>M3-22i (gap5 FinalReportTryIt): Copy per line, "Copied" for 2 s, and the two links, never outside the project.</summary>
public sealed class TryItCardTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("try-it-card-").FullName;
    private readonly FakeClipboard _clipboard = new();
    private readonly FakeLauncher _launcher = new();
    private readonly ManualTimeProvider _time = new(new DateTimeOffset(2026, 12, 10, 17, 0, 0, TimeSpan.Zero));
    private readonly List<(string Path, OpenVerb Verb)> _opened = [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Opener(List<(string, OpenVerb)> opened) : IFileOpener
    {
        public bool Open(string path, OpenVerb verb)
        {
            opened.Add((path, verb));
            return true;
        }
    }

    private sealed class Refusing : IClipboard
    {
#pragma warning disable CA2201 // the exception WinRT's clipboard raises when another app holds it
        public void SetText(string text) => throw new COMException("held", unchecked((int)0x800401D0));
#pragma warning restore CA2201
    }

    private TryItCard Card(Core.Delivery.TryIt.TryItPlan plan, IClipboard? clipboard = null)
    {
        using var repo = AppFixtures.FinalPassed();
        var section = TryItDisplay.Section(TryItDisplayTests.With(Facts(repo), plan));
        Assert.NotNull(section);
        var deps = new FinishDeps(new InlineDispatcher(), _time, clipboard ?? _clipboard, _launcher, _ => 15.00m,
            (_, _) => new PresentationError("x", "no check in this test")) { Opener = new Opener(_opened) };
        return new TryItCard(section, _root, deps);
    }

    [Fact]
    public void Copy_PutsTheExactCommand_MarksOnlyThatLine_ThenRevertsAfterTwoSeconds()
    {
        var card = Card(TryItDisplayTests.Run);
        var start = card.Steps[2].Line;

        start.CopyCommand.Execute(null);

        Assert.Equal(["npm start"], _clipboard.Texts);
        Assert.True(start.Copied);
        Assert.Equal(FinishText.Copied, start.CopyText);
        Assert.False(card.Steps[0].Line.Copied);
        Assert.Equal(FinishText.Copied, card.Outcome);

        card.Steps[0].Line.CopyCommand.Execute(null);
        Assert.False(start.Copied); // the earlier one goes back at once

        _time.Advance(TryItCard.CopiedFor);
        Assert.False(card.Steps[0].Line.Copied);
        Assert.Equal(FinishText.Copy, card.Steps[0].Line.CopyText);
        card.Close();
    }

    [Fact]
    public void Copy_ClipboardHeld_SaysSo_WithItsCode()
    {
        var card = Card(TryItDisplayTests.Run, new Refusing());

        card.LookAt!.Line!.CopyCommand.Execute(null);

        Assert.False(card.LookAt.Line.Copied);
        Assert.Equal(FinishText.CopyFailed, card.Outcome);
        Assert.Contains(FinishViewModel.ClipboardFailedCode, card.OutcomeCode, StringComparison.Ordinal);
    }

    [Fact]
    public void Steps_AreNamedForNarrator_WithTheirPlaceInTheList()
    {
        var card = Card(TryItDisplayTests.Run);

        Assert.Equal(FinishText.StepName(2, 3, "Run the tests", "npm test"), card.Steps[1].Name);
        Assert.True(card.HasBoxes);
        Assert.Null(card.Request);
    }

    [Fact]
    public void OpenSource_OpensTheProjectFile_TheM3_12Way()
    {
        File.WriteAllText(Path.Combine(_root, "README.md"), "# Shop\n");
        var card = Card(TryItDisplayTests.Run);

        card.OpenSourceCommand.Execute(null);

        var full = Path.Combine(_root, "README.md");
        Assert.Equal([(full, EditorRule.VerbFor(full))], _opened);
        Assert.Equal(string.Empty, card.Outcome);
    }

    [Fact]
    public void OpenSource_FileGone_SaysItCouldNotBeOpened_OpensNothing()
    {
        var card = Card(TryItDisplayTests.Library);

        card.OpenSourceCommand.Execute(null);

        Assert.Empty(_opened);
        Assert.Equal(FinishText.FileNotOpened, card.Outcome);
    }

    [Fact]
    public void OpenFolder_OpensTheProject_OrSaysItIsGone()
    {
        var card = Card(TryItDisplayTests.Nothing);

        card.OpenFolderCommand.Execute(null);
        Assert.Equal([_root], _launcher.Opened);

        Directory.Delete(_root, recursive: true);
        card.OpenFolderCommand.Execute(null);
        Directory.CreateDirectory(_root);
        Assert.Equal(FinishText.FolderGone, card.Outcome);
        Assert.False(card.CanOpenSource);
    }
}

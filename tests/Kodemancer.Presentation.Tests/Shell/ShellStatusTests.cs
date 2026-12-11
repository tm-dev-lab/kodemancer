using Kodemancer.Core.Delivery;
using Kodemancer.Presentation.Board;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Repos;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>The title bar chip, the Needs-you card and the Board header for the frames' states (frames 2 and 5, S4-S7).</summary>
public sealed class ShellStatusTests
{
    private static ProjectView Ready(FixtureRepo repo, decimal? cap = 15.00m) =>
        new("invoicer", repo.Root, ProjectPhase.Ready, AppFixtures.Read(repo, AppFixtures.Options(cap)), null);

    public static FixtureRepo Damaged() => FixtureRepo.Build(
        FixtureRepo.SourcePath("tests/fixtures/app/invoicer"), FixtureRepo.SourcePath("tests/fixtures/app/invoicer-damaged"));

    /// <summary>M3-36: a state a newer Kodemancer wrote (not damage, never repaired): the Board still says it can't read it.</summary>
    public static FixtureRepo Newer() => FixtureRepo.Build(
        FixtureRepo.SourcePath("tests/fixtures/app/invoicer"), FixtureRepo.SourcePath("tests/fixtures/app/invoicer-newer"));

    [Fact]
    public void Chip_NoProject_IsHidden() => Assert.Equal(ChipKind.Hidden, TitleChip.For(null).Kind);

    [Fact]
    public void Chip_Opening_IsSpinnerWithTheProjectName() =>
        Assert.Equal(new TitleChip(ChipKind.Spinner, "Opening invoicer", null, null),
            TitleChip.For(new ProjectView("invoicer", "x", ProjectPhase.Opening, null, null)));

    [Fact]
    public void Chip_LiveFixture_IsLiveWithSpendAgainstTheCap()
    {
        using var repo = AppFixtures.Live();

        var chip = TitleChip.For(Ready(repo));

        Assert.Equal((ChipKind.Live, "Building"), (chip.Kind, chip.Text));
        Assert.EndsWith(" / $15.00", chip.Spend, StringComparison.Ordinal);
        Assert.StartsWith("$", chip.Spend, StringComparison.Ordinal);
        Assert.InRange(chip.Fraction!.Value, 0, 1);
        Assert.Equal(chip.Text + ", " + chip.Spend, chip.AutomationName);
    }

    [Fact]
    public void Chip_NoCap_ShowsSpendWithoutBar()
    {
        using var repo = AppFixtures.Live();

        var chip = TitleChip.For(Ready(repo, cap: null));

        Assert.DoesNotContain("/", chip.Spend, StringComparison.Ordinal);
        Assert.Null(chip.Fraction);
    }

    [Fact]
    public void Chip_BlockedFixture_IsStuckWithoutTheFeatureNumber()
    {
        using var repo = AppFixtures.Blocked();

        var chip = TitleChip.For(Ready(repo));

        Assert.Equal((ChipKind.Error, "Stuck"), (chip.Kind, chip.Text));
        Assert.EndsWith(" / $15.00", chip.Spend, StringComparison.Ordinal);
    }

    [Fact]
    public void Chip_NoActiveFeature_IsPlain()
    {
        using var repo = AppFixtures.Base();

        Assert.Equal(new TitleChip(ChipKind.Plain, ShellText.NoActiveFeature, null, null), TitleChip.For(Ready(repo)));
    }

    [Fact]
    public void Chip_DamagedState_IsErrorCantBeRead()
    {
        using var repo = Damaged();

        Assert.Equal(new TitleChip(ChipKind.Error, "A feature can't be read", null, null), TitleChip.For(Ready(repo)));
    }

    /// <summary>Frame 2's pending approval lives in the running process (M3-07 broker, M3-10), not on disk: nothing to read yet.</summary>
    [Fact]
    public void NeedsYou_LiveFixture_NothingOnDisk()
    {
        using var repo = AppFixtures.Live();

        Assert.Equal(NeedsYouSummary.Nothing, NeedsYouSummary.For(Ready(repo)));
    }

    [Fact]
    public void NeedsYou_BlockedFixture_IsTheBlockedTaskWithCount()
    {
        using var repo = AppFixtures.Blocked();

        var summary = NeedsYouSummary.For(Ready(repo));

        Assert.Equal(new NeedsYouSummary(NeedsYouTone.Attention, "A task is stuck · Export invoices as CSV", 1), summary);
        Assert.Equal("Needs you, 1 item: A task is stuck · Export invoices as CSV", summary.AutomationName);
    }

    [Fact]
    public void Describe_PendingApproval_IsTheFramesWords() =>
        Assert.Equal("Run a command? · Export invoices as CSV",
            NeedsYouSummary.Describe(new NeedsYouItem("012", "T03", NeedsYouKind.PendingApproval, "pending_approval"), "Export invoices as CSV"));

    [Fact]
    public void NeedsYou_NoProjectOrNothingWaiting_IsNothingWaits()
    {
        using var repo = AppFixtures.Base();

        Assert.Equal(NeedsYouSummary.Nothing, NeedsYouSummary.For(null));
        Assert.Equal(NeedsYouSummary.Nothing, NeedsYouSummary.For(Ready(repo)));
        Assert.Equal("Needs you, Nothing waits for you", NeedsYouSummary.Nothing.AutomationName);
    }

    [Fact]
    public void NeedsYou_DamagedState_IsErrorCantBeRead()
    {
        using var repo = Damaged();

        Assert.Equal(new NeedsYouSummary(NeedsYouTone.Error, "A feature can't be read", 0), NeedsYouSummary.For(Ready(repo)));
    }

    [Fact]
    public void Subtitle_LiveFixture_ListsTheFeatureAndTheQueue()
    {
        using var repo = AppFixtures.Live();

        Assert.Equal("invoicer · 1 being built · 2 in line", BoardHeader.Subtitle(Ready(repo)));
    }

    [Fact]
    public void Subtitle_BlockedFixture_IsFrame5sLine()
    {
        using var repo = AppFixtures.Blocked();

        var subtitle = BoardHeader.Subtitle(Ready(repo));

        Assert.Equal("invoicer · 1 being built · 2 in line · 1 needs you", subtitle);
        Assert.EndsWith(" · 1 needs you", subtitle, StringComparison.Ordinal);
    }

    [Fact]
    public void Subtitle_NoDeliveryFolder_IsNoFeatureYet()
    {
        using var repo = AppFixtures.Base();
        Directory.Delete(repo.PathOf(".kodemancer"), recursive: true);

        Assert.Equal("invoicer · no feature yet", BoardHeader.Subtitle(Ready(repo)));
    }

    [Fact]
    public void StateErrorCard_DamagedState_NamesTheFileTheCodeAndTheFolder()
    {
        using var repo = Damaged();

        var card = StateErrorCard.For(Ready(repo))!;

        Assert.Equal(("012", ".kodemancer/state/012.json"), (card.SpecId, card.File));
        Assert.Equal("We couldn't read the progress of “Export invoices as CSV”", card.Title); // M3-35: never "Feature 012"
        Assert.DoesNotContain(".kodemancer", card.Body, StringComparison.Ordinal);
        Assert.Equal(repo.PathOf(".kodemancer/state"), card.Folder);
        // A write cut short (every status in the file is valid): the JSON reader's own words, with the line, as S7 shows.
        Assert.Equal("invalid_state", card.Code);
        Assert.StartsWith("Expected start of a property name or value, but instead reached end of data.", card.Detail, StringComparison.Ordinal);
        Assert.Contains("LineNumber: 43", card.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void StateErrorCard_HealthyProject_IsNull()
    {
        using var repo = AppFixtures.Live();

        Assert.Null(StateErrorCard.For(Ready(repo)));
    }
}

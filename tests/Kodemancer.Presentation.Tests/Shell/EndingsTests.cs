using Kodemancer.Core.Delivery.Events;
using Kodemancer.Presentation.Finish;
using Kodemancer.Presentation.Shell;
using Kodemancer.Presentation.Tests.Board;
using Kodemancer.Testing.Fakes;
using static Kodemancer.Presentation.Tests.Finish.FinishReaderTests;

namespace Kodemancer.Presentation.Tests.Shell;

/// <summary>M3-22h: a feature's ending (gap5/DeliveredTransition, DeliveredBanner, DeliveredBannerFailed, DeliveredToasts).</summary>
public sealed class EndingsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);
    private const string Shop = "Online shop for robot dog parts";

    [Fact]
    public void Route_DeliveredOnIdleBoardInFront_OpensTheReport_NoBanner_NoNotice()
    {
        var route = EndingDisplay.Route(FeatureEnding.Delivered, ShellPage.Board, WindowActivity.Idle, Now);

        Assert.Equal(new EndingRoute(true, false, false), route);
    }

    [Theory]
    [InlineData(ShellPage.Conversation)]
    [InlineData(ShellPage.Settings)]
    public void Route_DeliveredOnAnotherPage_Banner(ShellPage page) =>
        Assert.Equal(new EndingRoute(false, true, false), EndingDisplay.Route(FeatureEnding.Delivered, page, WindowActivity.Idle, Now));

    [Fact]
    public void Route_DeliveredOnBoardWhileTyping_Banner()
    {
        var typing = WindowActivity.Idle with { LastKeyAt = Now - TimeSpan.FromSeconds(1) };

        Assert.False(EndingDisplay.Route(FeatureEnding.Delivered, ShellPage.Board, typing, Now).OpenReport);
        Assert.True(EndingDisplay.Route(FeatureEnding.Delivered, ShellPage.Board, typing, Now + TimeSpan.FromSeconds(1)).OpenReport);
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void IsIdle_PersonInTheMiddleOfSomething_False(bool textBox, bool flyout, bool dragging, bool busy) =>
        Assert.False(EndingDisplay.IsIdle(new WindowActivity(true, textBox, flyout, dragging, null), Now, busy));

    [Fact]
    public void Route_WindowBehind_BannerAndOneNoticePerEnding()
    {
        var behind = WindowActivity.Idle with { InFront = false };

        Assert.Equal(new EndingRoute(false, true, true), EndingDisplay.Route(FeatureEnding.Delivered, ShellPage.Board, behind, Now));
        Assert.True(EndingDisplay.Route(FeatureEnding.FixStarted, ShellPage.Board, behind, Now).Notify);
        Assert.True(EndingDisplay.Route(FeatureEnding.Held, ShellPage.Board, behind, Now).Notify);
        Assert.True(EndingDisplay.Route(FeatureEnding.WaitsForYou, ShellPage.Board, behind, Now).Notify); // review F-04
    }

    [Fact]
    public void Route_GapOnIdleBoard_NeverOpensAnything()
    {
        // The lane's panel says it on the Board: no banner there either; other pages get one.
        Assert.Equal(new EndingRoute(false, false, false), EndingDisplay.Route(FeatureEnding.FixStarted, ShellPage.Board, WindowActivity.Idle, Now));
        Assert.Equal(new EndingRoute(false, false, false), EndingDisplay.Route(FeatureEnding.Held, ShellPage.Board, WindowActivity.Idle, Now));
        Assert.True(EndingDisplay.Route(FeatureEnding.Held, ShellPage.Review, WindowActivity.Idle, Now).Banner);
    }

    [Fact]
    public void Banner_DeliveredWithoutAPassedCheck_NeverClaimsEveryGoal()
    {
        using var repo = AppFixtures.FinalMet();
        var facts = Facts(repo);

        Assert.EndsWith(FinishText.AddedToYourProject, EndingDisplay.Banner("012", FeatureEnding.Delivered, Shop, null).Detail, StringComparison.Ordinal);
        Assert.EndsWith(FinishText.AddedToYourProject, EndingDisplay.Banner("012", FeatureEnding.Delivered, Shop, facts with { Final = null }).Detail,
            StringComparison.Ordinal);
        Assert.Equal(Shop + " is in your project. Every goal is met.",
            EndingDisplay.Notice(EndingDisplay.Banner("012", FeatureEnding.Delivered, Shop, facts), Shop, facts).Body);
    }

    [Fact]
    public void Banner_Delivered_AsApproved()
    {
        using var repo = AppFixtures.FinalMet();

        var banner = EndingDisplay.Banner("012", FeatureEnding.Delivered, Shop, Facts(repo));

        Assert.Equal(("Feature delivered", Shop + " · every goal is met", "Open the final report"), (banner.Title, banner.Detail, banner.Action));
        Assert.Equal((EndingTone.Success, ShellPage.Report), (banner.Tone, banner.Target));
        Assert.Equal("Feature delivered. " + Shop + " · every goal is met", banner.AutomationName);
    }

    [Fact]
    public void Banner_Gap_AsApproved()
    {
        var banner = EndingDisplay.Banner("012", FeatureEnding.FixStarted, Shop, null);

        Assert.Equal(("Final check found a gap", Shop + " · Kodemancer is fixing it by itself", "See the final check"),
            (banner.Title, banner.Detail, banner.Action));
        Assert.Equal((EndingTone.Info, ShellPage.FinalCheck), (banner.Tone, banner.Target));
    }

    [Fact]
    public void Banner_HeldAndWaits_OpenTheDelivery()
    {
        using var repo = AppFixtures.FinalFailed();

        var held = EndingDisplay.Banner("012", FeatureEnding.Held, Shop, Facts(repo));
        var waits = EndingDisplay.Banner("012", FeatureEnding.WaitsForYou, Shop, null);

        Assert.Equal(("Feature on hold", Shop + " · one goal is still not met"), (held.Title, held.Detail));
        Assert.Equal(("Feature finished", Shop + " · waits for you"), (waits.Title, waits.Detail));
        Assert.All([held, waits], b => Assert.Equal((EndingTone.Warning, ShellPage.Delivery, FinishText.OpenTheDelivery), (b.Tone, b.Target, b.Action)));
        Assert.NotEqual(held.Key, waits.Key);
    }

    [Fact]
    public void Notice_EachEnding_OneSentence()
    {
        var delivered = EndingDisplay.Notice(EndingDisplay.Banner("012", FeatureEnding.Delivered, Shop, null), Shop, null);
        var gap = EndingDisplay.Notice(EndingDisplay.Banner("012", FeatureEnding.FixStarted, Shop, null), Shop, null);
        var held = EndingDisplay.Notice(EndingDisplay.Banner("012", FeatureEnding.Held, Shop, null), Shop, null);

        Assert.Equal(Shop + " is in your project.", delivered.Body); // no facts read: no claim about the goals
        Assert.Equal("kodemancer-ending:report:012", delivered.Argument);
        Assert.Equal(Shop + ": one goal was not met. Kodemancer is fixing it by itself.", gap.Body);
        Assert.Equal(Shop + ": one goal is still not met. It was not added to your project.", held.Body);
        // Review F-04 (to confirm with the owner): the banner's approved words, never "delivered".
        var waits = EndingDisplay.Notice(EndingDisplay.Banner("012", FeatureEnding.WaitsForYou, Shop, null), Shop, null);
        Assert.Equal(("Feature finished", Shop + " is finished and waits for you.", "Open the delivery"), (waits.Title, waits.Body, waits.Button));
    }

    [Fact]
    public void FinishText_EndingWords_CountAware()
    {
        Assert.Equal(Shop + ": two goals were not met. Kodemancer is fixing it by itself.", FinishText.ToastGap(Shop, 2, false));
        Assert.Equal(Shop + ": a test failed on the finished work. Kodemancer is fixing it by itself.", FinishText.ToastGap(Shop, 1, true));
        Assert.Equal(Shop + " is in your project.", FinishText.ToastDelivered(Shop, everyGoalMet: false));
        Assert.Equal(Shop + " is delivered.", FinishText.IsDelivered(Shop));
        Assert.Equal(Shop + " is finished and waits for you.", FinishText.ToastWaits(Shop));
    }

    [Theory]
    [InlineData(ShellPage.Report, "012")]
    [InlineData(ShellPage.FinalCheck, "013")]
    [InlineData(ShellPage.Delivery, "012")]
    public void Parse_Argument_RoundTrips(ShellPage page, string spec) =>
        Assert.Equal((page, spec), EndingDisplay.Parse(EndingDisplay.Argument(page, spec)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kodemancer-ending:board:012")]
    [InlineData("kodemancer-ending;report")]
    [InlineData("other;report;012")]
    [InlineData("kodemancer-ending:report:../x")]
    public void Parse_UnknownArgument_Null(string? argument) => Assert.Null(EndingDisplay.Parse(argument));

    [Fact]
    public async Task EndAsync_DeliveredOnIdleBoard_AnnouncesThenOpensTheReportAfterTheHold()
    {
        var (vm, time, opened, notices) = Make(_ => Fact());
        string? delivered = null;
        vm.Delivered = s => delivered = s;

        await vm.EndAsync("012", FeatureEnding.Delivered);

        Assert.Equal("012", delivered);
        Assert.Equal(Shop + " is delivered.", vm.Announcement);
        Assert.Empty(opened);
        time.Advance(MotionCatalog.ReportOpenHold);
        Assert.Equal([(ShellPage.Report, "012")], opened);
        Assert.False(vm.HasBanner);
        Assert.Empty(notices.Shown);
    }

    [Fact]
    public async Task EndAsync_PersonStartsTypingDuringTheHold_BannerInstead()
    {
        var window = new FakeWindow();
        var (vm, time, opened, _) = Make(_ => Fact(), window);

        await vm.EndAsync("012", FeatureEnding.Delivered);
        window.Activity = WindowActivity.Idle with { TextBoxFocused = true };
        time.Advance(MotionCatalog.ReportOpenHold);

        Assert.Empty(opened);
        Assert.Equal("ending:delivered", vm.Word);
    }

    [Fact]
    public async Task EndAsync_OnAnotherPage_Banner_ActOpensItsPage()
    {
        var (vm, _, opened, _) = Make(_ => null);
        vm.Page = () => ShellPage.Conversation;
        vm.TitleOf = _ => Shop;

        await vm.EndAsync("012", FeatureEnding.FixStarted);

        Assert.Equal("ending:gap", vm.Word);
        Assert.Equal(Shop + " · Kodemancer is fixing it by itself", vm.Banner!.Detail);
        vm.ActCommand.Execute(null);
        Assert.Equal([(ShellPage.FinalCheck, "012")], opened);
        Assert.False(vm.HasBanner);
    }

    [Fact]
    public async Task Dismiss_SameEndingAgain_StaysHidden_ALaterEndingShows()
    {
        var (vm, _, _, _) = Make(_ => null);
        vm.Page = () => ShellPage.Settings;

        await vm.EndAsync("012", FeatureEnding.FixStarted);
        vm.DismissCommand.Execute(null);
        await vm.EndAsync("012", FeatureEnding.FixStarted);
        Assert.False(vm.HasBanner);

        await vm.EndAsync("012", FeatureEnding.Delivered);
        Assert.Equal("ending:delivered", vm.Word);
    }

    [Fact]
    public async Task EndAsync_WindowBehind_OneNoticePerEnding()
    {
        var window = new FakeWindow { Activity = WindowActivity.Idle with { InFront = false } };
        var (vm, time, opened, notices) = Make(_ => Fact(), window);

        await vm.EndAsync("012", FeatureEnding.Delivered);
        await vm.EndAsync("012", FeatureEnding.WaitsForYou);
        time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal([("Feature delivered", "Open the final report"), ("Feature finished", "Open the delivery")],
            notices.Shown.Select(n => (n.Title, n.Button)));
        Assert.Equal(2, vm.NoticesSent);
        Assert.Empty(opened);
        Assert.Equal("ending:waits", vm.Word);
    }

    [Fact]
    public async Task Activate_NoticeArgument_OpensItsPage_AndClearsItsBanner()
    {
        var window = new FakeWindow { Activity = WindowActivity.Idle with { InFront = false } };
        var (vm, _, opened, notices) = Make(_ => null, window);
        vm.Page = () => ShellPage.Settings;
        await vm.EndAsync("012", FeatureEnding.Held);

        Assert.Equal("kodemancer-ending:delivery:012", Assert.Single(notices.Shown).Argument);
        Assert.False(vm.Activate("nonsense"));
        Assert.False(vm.Activate("kodemancer-ending:report:012")); // well formed, but never sent
        Assert.True(vm.Activate("kodemancer-ending:delivery:012"));

        Assert.Equal([(ShellPage.Delivery, "012")], opened);
        Assert.False(vm.HasBanner);
    }

    /// <summary>Review F-02: spec ids repeat across projects; an old notification after another project opened opens nothing.</summary>
    [Fact]
    public async Task Activate_AfterAnotherProjectOpened_OpensNothing()
    {
        var window = new FakeWindow { Activity = WindowActivity.Idle with { InFront = false } };
        var (vm, _, opened, notices) = Make(_ => null, window);
        await vm.EndAsync("012", FeatureEnding.Delivered);
        var argument = Assert.Single(notices.Shown).Argument;

        vm.Follow("/other-project");

        Assert.False(vm.Activate(argument));
        Assert.Empty(opened);
    }

    /// <summary>Review F-01: a gap or a hold on the Board shows no banner there (the panel says it); the next page shows it.</summary>
    [Theory]
    [InlineData(FeatureEnding.FixStarted, "ending:gap")]
    [InlineData(FeatureEnding.Held, "ending:held")]
    public async Task EndAsync_GapOnBoard_NoBannerThere(FeatureEnding ending, string word)
    {
        var (vm, _, opened, _) = Make(_ => null);
        var page = ShellPage.Board;
        vm.Page = () => page;

        await vm.EndAsync("012", ending);
        Assert.False(vm.HasBanner);
        vm.OnPage(ShellPage.Board);
        Assert.False(vm.HasBanner);

        page = ShellPage.Settings;
        vm.OnPage(page);
        Assert.Equal(word, vm.Word);
        vm.OnPage(ShellPage.Review); // shown once; dismissing is the person's
        Assert.Equal(word, vm.Word);
        Assert.Empty(opened);
    }

    /// <summary>Review F-03: the Board keeps the delivered lane during the hold and gets it back once the report opened.</summary>
    [Fact]
    public async Task EndAsync_DeliveredHold_ReleasesTheBoardOnceTheReportOpened()
    {
        var (vm, time, opened, _) = Make(_ => Fact());
        var events = new List<string>();
        vm.Delivered = s => events.Add("delivered " + s);
        vm.Released = () => events.Add("released");
        vm.Open = (p, s) => events.Add("open " + p);

        await vm.EndAsync("012", FeatureEnding.Delivered);
        Assert.Equal(["delivered 012"], events);
        time.Advance(MotionCatalog.ReportOpenHold);

        Assert.Equal(["delivered 012", "open Report", "released"], events);
        Assert.Empty(opened);
    }

    [Fact]
    public async Task Follow_DuringTheHold_ReleasesTheBoard()
    {
        var (vm, _, _, _) = Make(_ => Fact());
        var released = 0;
        vm.Released = () => released++;

        await vm.EndAsync("012", FeatureEnding.Delivered);
        vm.Follow("/other");

        Assert.Equal(1, released);
    }

    [Fact]
    public async Task Follow_AnotherProject_ClearsTheBanner_AndCancelsTheHold()
    {
        var (vm, time, opened, _) = Make(_ => Fact());

        await vm.EndAsync("012", FeatureEnding.Delivered);
        vm.Follow("/other");
        time.Advance(TimeSpan.FromSeconds(2));

        Assert.Empty(opened);
        Assert.Equal((false, string.Empty), (vm.HasBanner, vm.Announcement));
    }

    [Fact]
    public void OnDelivery_OtherEvents_Ignored()
    {
        var (vm, _, _, _) = Make(_ => null);

        vm.OnDelivery(new FinalCopyReady("012"));

        Assert.False(vm.HasBanner);
    }

    private static FinishFacts? _facts;

    private static FinishFacts Fact()
    {
        if (_facts is null)
        {
            using var repo = AppFixtures.FinalMet();
            _facts = Facts(repo) with { Title = Shop };
        }
        return _facts;
    }

    private static (EndingsViewModel Vm, ManualTimeProvider Time, List<(ShellPage, string)> Opened, FakeNotices Notices) Make(
        Func<string, FinishFacts?> read, FakeWindow? window = null)
    {
        var time = new ManualTimeProvider(Now);
        var notices = new FakeNotices();
        var opened = new List<(ShellPage, string)>();
        var vm = new EndingsViewModel(new EndingDeps(new InlineDispatcher(), time, window ?? new FakeWindow(), notices, (_, spec) => read(spec)))
        {
            Open = (page, spec) => opened.Add((page, spec)),
        };
        vm.Follow("/invoicer");
        return (vm, time, opened, notices);
    }

    private sealed class FakeWindow : IWindowActivity
    {
        public WindowActivity Activity { get; set; } = WindowActivity.Idle;

        public WindowActivity Now() => Activity;
    }

    private sealed class FakeNotices : ISystemNotices
    {
        public List<SystemNotice> Shown { get; } = [];

        public void Show(SystemNotice notice) => Shown.Add(notice);
    }
}

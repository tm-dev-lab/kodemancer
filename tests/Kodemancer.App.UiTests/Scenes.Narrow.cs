using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.Core.Tools;

namespace Kodemancer.App.UiTests;

/// <summary>
/// M3-22f (owner, 2026-12-11: narrow windows are supported): the screens at 600 px and at the smallest window, 480 x 540
/// (<c>Narrow.MinWindowWidth</c>, <c>Narrow.MinWindowHeight</c> in the app). Each scene captures the screen and walks it with
/// Tab (its own state name per size, so the walk runs at each size), then checks what a narrow window must keep: the controls
/// that matter lie inside the window (nothing pushed past its right edge), the navigation is the rail with its menu button,
/// and the title bar leaves its status chip out below 600 px.
/// </summary>
public sealed partial class Scenes
{
    /// <summary>UI Automation's "leave this axis as it is" for SetScrollPercent (UIA_ScrollPatternNoScroll).</summary>
    private const double NoScroll = -1;

    private static readonly Launch Smallest = new("dark", 480, 540);

    /// <summary>The live Board: the lane's columns scroll sideways, its header stacks, New feature stays in the window.</summary>
    [Theory]
    [InlineData(600, 760)]
    [InlineData(480, 540)]
    public void Board_Narrow(int width, int height) =>
        Run("board", $"narrow-{width}", new Launch("dark", width, height), "board:content",
            world => new Launch("dark", width, height) { Path = Running(world), SpendCap = 15.00m },
            settle: app => app.WaitForReport("board", "T03:Building"),
            after: app => Inside(app, ("New feature", ControlType.Button), ("Open navigation", ControlType.Button), ("Guided", ControlType.Button),
                ("Autonomous", ControlType.Button)));

    /// <summary>A stopped feature: the chip reads "Stopped · needs you" from 600 px, and is left out below (gap4 question 4).</summary>
    [Theory]
    [InlineData(600, 760, true)]
    [InlineData(480, 540, false)]
    public void Board_StoppedNarrow_ChipOnlyFrom600(int width, int height, bool chip) =>
        Run("board", $"stopped-narrow-{width}", new Launch("dark", width, height), "board:content",
            world => new Launch("dark", width, height) { Path = world.Project("invoicer", "invoicer", "invoicer-stopped") },
            settle: app => app.WaitUntil(() => app.BoundsOf("See what's stuck", ControlType.Button) is not null, () => "the stopped lane never showed See what's stuck"),
            after: app =>
            {
                Assert.Equal(chip, app.BoundsOf("Stopped · needs you") is not null);
                Inside(app, ("See what's stuck", ControlType.Button));
            });

    /// <summary>The stuck panel in a narrow window: its actions wrap instead of leaving the window.</summary>
    [Fact]
    public void NeedsYou_StuckNarrow() =>
        Run("needs-you", "stuck-narrow", Smallest, "needs-you:stuck",
            world => Smallest with { Path = world.Project("invoicer", "invoicer", "invoicer-stopped") },
            act: app => app.PressStartingWith("See what's stuck"), before: "board:content",
            settle: app => app.WaitUntil(() => app.BoundsOf("Open the log", ControlType.Button) is not null, () => "the stuck panel never showed Open the log"),
            after: app => Inside(app, ("Try again with a note", ControlType.Button), ("Change the task", ControlType.Button),
                ("Show details", ControlType.Button), ("Open the log", ControlType.Button), ("Copy details", ControlType.Button)));

    /// <summary>
    /// Review F1: a waiting command on the Needs you page at the smallest window. Its bar (Allow, Don't allow, More choices,
    /// the note, Show details) is one row while it fits; in the stacked panel each part goes on its own line and the buttons wrap.
    /// </summary>
    [Fact]
    public void NeedsYou_CommandNarrow() =>
        Run("needs-you", "command-narrow", Smallest, "needs-you:command", world => Asking(world, Smallest, "ask"),
            act: app =>
            {
                ApprovePlan(app);
                PanelDrawn(app);
                OpenNeedsYouFromRail(app);
            }, before: "board:no-feature",
            after: app => Inside(app, ("Allow", ControlType.Button), ("Don't allow", ControlType.Button), ("More choices", ControlType.Button),
                ("Show details", ControlType.Button)));

    /// <summary>
    /// Review F2: the budget question at the smallest window after Not now. Its note ("It stays here until you decide.")
    /// keeps a readable width: side by side only with 80 px or more, else the bar stacks and the note has the panel's width.
    /// </summary>
    [Fact]
    public void NeedsYou_BudgetNotNowNarrow() =>
        Run("needs-you", "budget-narrow", Smallest, "needs-you:budget",
            world => Smallest with { Path = world.Project("invoicer", "invoicer", "invoicer-parked") },
            act: app => OpenNeedsYouFromRail(app), before: "board:content",
            after: app =>
            {
                app.Press("Not now");
                app.WaitUntil(() => app.BoundsOf("It stays here", ControlType.Text) is not null, () => "Not now never showed its note");
                Inside(app, ("Not now", ControlType.Button), ("Show details", ControlType.Button), ("It stays here", ControlType.Text));
                var note = app.BoundsOf("It stays here", ControlType.Text).GetValueOrDefault();
                Assert.True(note.Width >= 80, $"the note after Not now is squeezed to {note.Width} px");
            });

    /// <summary>Conversation with a plan: below 960 px of page the plan sits under the conversation, Approve plan in its bar.</summary>
    [Theory]
    [InlineData(600, 760)]
    [InlineData(480, 540)]
    public void Conversation_PlanNarrow(int width, int height) =>
        Run("conversation", $"plan-narrow-{width}", new Launch("dark", width, height), "conversation:plan",
            world => Planning(world, "dark") with { Width = width, Height = height },
            app => app.Press("Open Monthly statement for each customer"), before: "board:no-feature",
            after: app => Inside(app, ("Approve plan", ControlType.Button)));

    /// <summary>Settings in one column: every card keeps the window's width.</summary>
    [Theory]
    [InlineData(600, 760)]
    [InlineData(480, 540)]
    [InlineData(480, 900)] // the stacked column without the scroll that takes the services list out of view
    public void Settings_Narrow(int width, int height) =>
        Run("settings", $"narrow-{width}x{height}", new Launch("dark", width, height), "settings",
            world => Settings(world, "dark") with { Width = width, Height = height },
            app => app.Navigate("Settings"), before: "board:no-feature",
            after: app => Inside(app, ("Add an AI service", ControlType.Button)));

    /// <summary>gap4/SidebarOverlay at the smallest window: the pane opens over the page on its own surface.</summary>
    [Fact]
    public void Shell_NavigationOverlay_Narrow() =>
        Run("shell", "nav-overlay-narrow", Smallest, "board:content",
            world => Smallest with { Path = Running(world), SpendCap = 15.00m },
            act: app => app.Press("Open navigation"),
            settle: app => app.WaitUntil(() => app.BoundsOf("Close navigation", ControlType.Button) is not null,
                () => "the pane never opened over the page"));

    /// <summary>The start screen: Recent projects goes under the left column.</summary>
    [Fact]
    public void Start_RecentNarrow() =>
        Run("start", "recent-narrow", Smallest, "start", world =>
        {
            world.Connections(3);
            world.Recent(@"D:\work\docs-site", Now.AddDays(-30));
            world.Recent(world.Project("billing-api", "invoicer"), Now.AddDays(-2));
            world.Recent(Running(world), Now.AddMinutes(-3));
            return Smallest;
        }, after: app => Inside(app, ("Open project", ControlType.Button)));

    /// <summary>The Autonomous consent dialog narrows with the window; its note goes under Cancel and Turn on Autonomous.</summary>
    [Fact]
    public void Autonomous_ConsentNarrow() =>
        Run("autonomous", "consent-narrow", Smallest, "board:autonomous-consent",
            world => Smallest with { Path = Running(world), SpendCap = 15.00m },
            act: app => app.Press("Autonomous"), before: "board:content",
            after: app => Inside(app, ("Turn on Autonomous", ControlType.Button)));

    /// <summary>
    /// Below 1280 px the navigation is the rail, where Needs you is a list item ("Needs you, 1 item: …"), not the expanded
    /// pane's card button (CI run ci/M3-22fe).
    /// </summary>
    private static void OpenNeedsYouFromRail(AppSession app)
    {
        var item = Retry.WhileNull(
            () => app.Window.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
                .FirstOrDefault(e => (e.Properties.Name.ValueOrDefault ?? string.Empty).StartsWith("Needs you", StringComparison.Ordinal)),
            TimeSpan.FromSeconds(10)).Result;
        Assert.True(item is not null, "no Needs you item in the rail");
        // The rail item opens the page on ItemInvoked (SelectsOnInvoked is off), so it is invoked, as a click would.
        if (item.Patterns.Invoke.IsSupported)
            item.Patterns.Invoke.Pattern.Invoke();
        else
            item.Patterns.SelectionItem.Pattern.Select();
    }

    /// <summary>
    /// Each named control lies within the window's left and right edges (1 px of rounding). The Tab walk runs before this
    /// and leaves the page scrolled, and a control scrolled out of its viewport reports empty bounds (UI Automation focus
    /// does not scroll a WinUI page: CI run 2), so the page is scrolled through its Scroll pattern until the control shows.
    /// </summary>
    private static void Inside(AppSession app, params (string Name, ControlType Type)[] controls)
    {
        var window = app.Window.BoundingRectangle;
        foreach (var (name, type) in controls)
        {
            var element = app.Window.FindAllDescendants(cf => cf.ByControlType(type))
                .FirstOrDefault(e => (e.Properties.Name.ValueOrDefault ?? string.Empty).StartsWith(name, StringComparison.Ordinal));
            Assert.True(element is not null, $"\"{name}\" is not in the window at {window.Width} px");
            ScrollToShow(app, element, name, type);
            app.WaitUntil(() => app.BoundsOf(name, type) is { Width: > 0 }, () => $"\"{name}\" never came into view at {window.Width} px");
            var b = app.BoundsOf(name, type).GetValueOrDefault();
            Assert.True(b.Left >= window.Left - 1 && b.Right <= window.Right + 1,
                $"\"{name}\" ({b.Left}..{b.Right}) leaves the window ({window.Left}..{window.Right})");
        }
    }

    /// <summary>The nearest vertically scrollable ancestor goes to its top, then down a step at a time until the control shows.</summary>
    private static void ScrollToShow(AppSession app, AutomationElement element, string name, ControlType type)
    {
        if (app.BoundsOf(name, type) is { Width: > 0 })
            return;
        for (var at = element.Parent; at is not null; at = at.Parent)
        {
            if (!at.Patterns.Scroll.IsSupported || !at.Patterns.Scroll.Pattern.VerticallyScrollable.ValueOrDefault)
                continue;
            var scroll = at.Patterns.Scroll.Pattern;
            scroll.SetScrollPercent(NoScroll, 0);
            Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(50));
            for (var step = 0; step < 60 && app.BoundsOf(name, type) is not { Width: > 0 } && scroll.VerticalScrollPercent.ValueOrDefault < 100; step++)
            {
                scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
                Wait.UntilInputIsProcessed(TimeSpan.FromMilliseconds(50));
            }
            return;
        }
    }
}

using Kodemancer.Presentation;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;

namespace Kodemancer.App.Views;

/// <summary>Small x:Bind functions the views share (visibility from view-model state). No logic beyond the mapping.</summary>
public static class Ui
{
    public static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility Hide(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowIf(object? value) => value is null ? Visibility.Collapsed : Visibility.Visible;

    public static Visibility ShowIfText(string? value) => string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible;

    /// <summary>A row shown when either of its two texts is there (the card's chip row: the badge or "Decided alone").</summary>
    public static Visibility ShowIfAnyText(string? first, string? second) => string.IsNullOrEmpty(first) && string.IsNullOrEmpty(second)
        ? Visibility.Collapsed : Visibility.Visible;

    // x:Bind function arguments take paths and literals, not enum members, so each case has its own function.
    public static Visibility Attention(RecentStatusTone tone) => Show(tone == RecentStatusTone.Attention);

    public static Visibility Missing(RecentStatusTone tone) => Show(tone == RecentStatusTone.Missing);

    public static Visibility Plain(RecentStatusTone tone) => Show(tone == RecentStatusTone.Plain);

    public static Visibility NewProject(BoardHostState state) => Show(state == BoardHostState.NewProject);

    /// <summary>The lane area: the active lane, or "No feature is running" (S7 leaves both out instead of guessing).</summary>
    public static Visibility LaneArea(bool hasLane, bool noFeature) => Show(hasLane || noFeature);

    /// <summary>Text for a binding whose value may be absent (a card's try, spend or badge).</summary>
    public static string Text(string? value) => value ?? string.Empty;

    public static Visibility CardWaiting(CardTone tone) => Show(tone == CardTone.Waiting);

    public static Visibility CardStuck(CardTone tone) => Show(tone == CardTone.Stuck);

    public static Visibility CardInfo(CardTone tone) => Show(tone == CardTone.Info);

    /// <summary>The running line in the text colour with a dot: working (success dot) or waiting (warning dot).</summary>
    public static Visibility RunningPlain(RunningTone tone) => Show(tone is RunningTone.Working or RunningTone.Waiting);

    public static Visibility RunningWorking(RunningTone tone) => Show(tone == RunningTone.Working);

    public static Visibility RunningWaiting(RunningTone tone) => Show(tone == RunningTone.Waiting);

    public static Visibility RunningStuck(RunningTone tone) => Show(tone == RunningTone.Stuck);

    public static Visibility RunningStopped(RunningTone tone) => Show(tone == RunningTone.Stopped);

    public static Visibility Failed(BoardHostState state) => Show(state == BoardHostState.Failed);

    public static Visibility Skeleton(BoardHostState state, bool skeleton) => Show(state == BoardHostState.Opening && skeleton);

    public static Visibility NeedsAttention(NeedsYouTone tone) => Show(tone == NeedsYouTone.Attention);

    public static Visibility NeedsError(NeedsYouTone tone) => Show(tone == NeedsYouTone.Error);

    public static Visibility NeedsPlain(NeedsYouTone tone) => Show(tone == NeedsYouTone.Plain);

    public static Visibility ChipVisible(ChipKind kind) => Show(kind != ChipKind.Hidden);

    public static Visibility ChipSpinner(ChipKind kind) => Show(kind == ChipKind.Spinner);

    public static Visibility ChipLive(ChipKind kind) => Show(kind == ChipKind.Live);

    public static Visibility ChipError(ChipKind kind) => Show(kind == ChipKind.Error);

    /// <summary>M3-24 (gap3/Paused): the chip's grey dot once paused, its info dot while the current step finishes.</summary>
    public static Visibility ChipPaused(ChipKind kind) => Show(kind == ChipKind.Paused);

    public static Visibility ChipPausing(ChipKind kind) => Show(kind == ChipKind.Pausing);

    /// <summary>The spend bar's fill: the brand colour, amber from 80% (gap3/SpendingWarning), grey while paused.</summary>
    public static Visibility BarBrand(bool warn, ChipKind kind) => Show(!warn && kind is not (ChipKind.Paused or ChipKind.Pausing));

    public static Visibility BarWarn(bool warn, ChipKind kind) => Show(warn && kind is not (ChipKind.Paused or ChipKind.Pausing));

    public static Visibility BarMuted(ChipKind kind) => Show(kind is ChipKind.Paused or ChipKind.Pausing);

    /// <summary>The lane's spend bar: the brand colour, amber from 80%.</summary>
    public static Visibility LaneBarBrand(bool warn) => Show(!warn);

    public static Visibility LaneBarWarn(bool warn) => Show(warn);

    /// <summary>The title bar Pause's glyph: pause, a clock while the current step finishes, play to resume (Segoe Fluent Icons).</summary>
    public static string PauseGlyph(PauseState state) => state switch
    {
        PauseState.Pausing => "\uE823",
        PauseState.Resume => "\uE768",
        _ => "\uE769",
    };

    public static Visibility RunningPaused(RunningTone tone) => Show(tone == RunningTone.Paused);

    /// <summary>The paused banner's area: the banner, or the line saying a pause or resume was not saved.</summary>
    public static Visibility PausedArea(bool paused, PresentationError? problem) => Show(paused || problem is not null);

    // M3-24 (gap3/Parked): a stopped row's icon and edge by why it stopped.
    public static Visibility ParkedBudget(ParkedTone tone) => Show(tone == ParkedTone.Budget);

    public static Visibility ParkedStuck(ParkedTone tone) => Show(tone == ParkedTone.Stuck);

    public static Visibility ParkedWaiting(ParkedTone tone) => Show(tone == ParkedTone.Waiting);

    /// <summary>The amber edge of a row that still waits for the user (an answered row goes quiet).</summary>
    public static Visibility ParkedWarnEdge(ParkedTone tone, bool hasAction) => Show(hasAction && tone != ParkedTone.Stuck);

    public static Visibility HasCount(int count) => Show(count > 0);

    public static string Count(int count) => count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static Visibility ShowNotGit(OpenFailure? failure) => Show(failure is { IsNotGit: true });

    public static Visibility ShowNotFound(OpenFailure? failure) => Show(failure is { IsNotGit: false });

    public static Visibility ShowStart(OpenFailure? failure) => Show(failure is null);

    public static double BarWidth(double? fraction, double width) => Math.Clamp(fraction ?? 0, 0, 1) * width;

    public static string Code(PresentationError? error) => error?.Code ?? string.Empty;

    /// <summary>M3-24: the switch segment's state for Narrator (UIA ItemStatus): "Selected" or nothing.</summary>
    public static string Selected(bool selected) => selected ? AutonomyText.Selected : string.Empty;

    /// <summary>The Guided segment: selected while the feature is not Autonomous.</summary>
    public static string SelectedUnless(bool autonomous) => Selected(!autonomous);

    public static string Detail(PresentationError? error) => error?.Detail ?? string.Empty;
}

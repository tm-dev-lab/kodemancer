using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-22j (gap5/BoardWhoIsWorking, WhoIsWorkingNarrow): the card's live block. Its lines follow the card's measured width
/// (<see cref="WorkingBlock.FormFor"/>); its Narrator name is always whole. The step cross-fades when it changes, the block fades
/// when it leaves, and the dot breathes only with full motion (never in screenshots or with reduced motion).
/// </summary>
public sealed partial class CardView
{
    private string? _shownStep;
    private bool _leaving;
    private bool _breathing;

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CardViewModel.Working))
            ShowWorking(animate: true);
        else if (e.PropertyName is nameof(CardViewModel.LogMissing) && ViewModel.Working is { } block && ViewModel.WorkingOpen)
            WorkingContent.Show(block, ViewModel.LogMissing);
    }

    /// <summary>Reduced motion switched, or the window came to the front or left it: the dot's breathe follows.</summary>
    private void OnGateChanged() => ShowWorking(animate: false);

    private void ShowWorking(bool animate)
    {
        var motion = Gate;
        var animates = animate && (motion?.Animates ?? false);
        var reduced = motion?.Reduced ?? false;
        if (ViewModel.Working is not { } block)
        {
            HideWorking(animates, reduced);
            return;
        }
        _leaving = false;
        var width = ActualWidth > 0 ? ActualWidth : 200;
        var lines = block.Lines(WorkingBlock.FormFor(width));
        WorkingRoleText.Text = lines.Role;
        Set(WorkingRoleRest, lines.RoleRest);
        // The wide form's second line (effort · know-how) is muted; the default form's (model · effort) is not.
        Set(WorkingSecond, lines.SecondMuted ? null : lines.Second);
        Set(WorkingSecondMuted, lines.SecondMuted ? lines.Second : null);
        Set(WorkingThird, lines.Third);
        AutomationProperties.SetName(WorkingButton, block.Name);
        ToolTipService.SetToolTip(WorkingButton, block.Tooltip);
        // Under 140 px the top row keeps only the spend (the try is in the tooltip and the flyout) and Decided alone keeps its mark and count.
        Compact(WorkingBlock.Compact(width));
        var appearing = WorkingButton.Visibility != Visibility.Visible;
        WorkingButton.Visibility = Visibility.Visible;
        if (animates && !appearing && lines.Third is not null && _shownStep is not null && _shownStep != block.Step)
            Motion.Appear(WorkingThird, MotionMoment.WorkingStepChanges, reduced);
        _shownStep = block.Step;
        Breathe(MotionCatalog.LiveDotBreathes(reduced, motion?.Animates ?? false, motion?.InFront ?? true));
        if (ViewModel.WorkingOpen)
            WorkingContent.Show(block, ViewModel.LogMissing);
    }

    private void HideWorking(bool animates, bool reduced)
    {
        Compact(false);
        _shownStep = null;
        if (WorkingButton.Visibility != Visibility.Visible || _leaving)
            return;
        WorkingFlyoutHost.Hide();
        Breathe(false);
        if (!animates)
        {
            WorkingButton.Visibility = Visibility.Collapsed;
            return;
        }
        _leaving = true;
        Motion.Disappear(WorkingButton, MotionMoment.WorkingBlockLeaves, reduced, () =>
        {
            if (_leaving && ViewModel.Working is null)
                WorkingButton.Visibility = Visibility.Collapsed;
            _leaving = false;
        });
    }

    /// <summary>The flyout opens: filled with the block as it is now, then kept current while open (the Board ticks its clock).</summary>
    private void OnWorkingOpening(object? sender, object e)
    {
        var animates = Gate?.Animates ?? true;
        WorkingFlyoutHost.AreOpenCloseAnimationsEnabled = false;
        if (ViewModel.Working is { } block)
            WorkingContent.Show(block, ViewModel.LogMissing);
        ViewModel.WorkingOpen = true;
        if (animates)
            Motion.Appear(WorkingContent, MotionMoment.WorkingFlyoutAppears, Gate?.Reduced ?? false);
    }

    private void OnWorkingClosed(object? sender, object e)
    {
        ViewModel.WorkingOpen = false;
        ViewModel.LogMissing = false;
        // The button's flyout gives focus back to the block itself; when the block is leaving (no one works on the card now),
        // the card takes it instead of a button about to collapse.
        if (ViewModel.Working is null)
            Focus(FocusState.Programmatic);
    }

    private void Compact(bool on)
    {
        CornerText.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        DecidedWords.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        DecidedCount.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Starts or stops the dot's breathe only when that changes (a tick never restarts it).</summary>
    private void Breathe(bool on)
    {
        if (on == _breathing)
            return;
        _breathing = on;
        Motion.Breathe(LiveHalo, on);
    }

    private static void Set(TextBlock text, string? value)
    {
        text.Text = value ?? string.Empty;
        text.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
    }
}

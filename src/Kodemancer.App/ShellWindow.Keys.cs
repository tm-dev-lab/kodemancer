using Kodemancer.App.Platform;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Kodemancer.App;

/// <summary>
/// Keyboard (S11): Ctrl+O open project, Ctrl+1..3 the pages, Ctrl+4 Needs you, Ctrl+, Settings, Ctrl+N new feature,
/// Alt+Left back, Esc closes the S3b overlay, the Autonomous consent dialog (M3-24) and the close dialog (M3-28, as Keep working), Ctrl+Shift+P the one Pause (M3-24 UI
/// part B; free in the S11 keymap, and it acts even while a dialog is open: stopping all work is never behind a dialog).
/// Tab order follows reading order; focus is never trapped outside a dialog. M3-16 completes S11: F6 and Shift+F6 move
/// between the regions (title bar, navigation, page), Alt then S opens Settings (the other access keys sit on their buttons,
/// <see cref="KeymapText"/>); the full list is <c>docs/design/keymap.md</c>.
/// </summary>
public sealed partial class ShellWindow
{
    /// <summary>The comma key (VK_OEM_COMMA); VirtualKey has no named member for it.</summary>
    private const VirtualKey Comma = (VirtualKey)188;

    private void SetUpKeys()
    {
        Add(VirtualKey.O, VirtualKeyModifiers.Control, () => ViewModel.OpenProjectCommand.Execute(null));
        Add(VirtualKey.Number1, VirtualKeyModifiers.Control, () => ViewModel.Navigate(ShellPage.Conversation));
        Add(VirtualKey.Number2, VirtualKeyModifiers.Control, () => ViewModel.Navigate(ShellPage.Board));
        Add(VirtualKey.Number3, VirtualKeyModifiers.Control, () => ViewModel.Navigate(ShellPage.Review));
        Add(VirtualKey.Number4, VirtualKeyModifiers.Control, () => ViewModel.GoToNeedsYouCommand.Execute(null));
        Add(Comma, VirtualKeyModifiers.Control, () => ViewModel.Navigate(ShellPage.Settings));
        Add(VirtualKey.N, VirtualKeyModifiers.Control, () =>
        {
            if (ViewModel.Board.NewFeatureCommand.CanExecute(null))
                ViewModel.Board.NewFeatureCommand.Execute(null);
        });
        Add(VirtualKey.Left, VirtualKeyModifiers.Menu, () => ViewModel.GoBackCommand.Execute(null));
        Add(VirtualKey.F6, VirtualKeyModifiers.None, () => MoveRegion(+1));
        Add(VirtualKey.F6, VirtualKeyModifiers.Shift, () => MoveRegion(-1));
        AccessKeyGate.Install(() => ViewModel.IsModalOpen); // review F-01: no access key acts behind a dialog
        SettingsItem.AccessKey = KeymapText.SettingsKey;
        SettingsItem.AccessKeyInvoked += (_, args) =>
        {
            if (AccessKeyGate.Refuses(args))
                return;
            args.Handled = true;
            ViewModel.Navigate(ShellPage.Settings);
        };
        Add(VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () =>
        {
            if (ViewModel.TogglePauseCommand.CanExecute(null))
                ViewModel.TogglePauseCommand.Execute(null);
        }, whileModal: true);
        Add(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (ViewModel.CloseRunning.IsOpen)
                ViewModel.CloseRunning.KeepWorkingCommand.Execute(null); // M3-28: Esc keeps working (a no-op once finishing)
            else if (ViewModel.IsRunIdentityOpen)
                ViewModel.RunIdentityForm.CancelCommand.Execute(null); // M3-38: nothing starts
            else if (ViewModel.Finish.IsIdentityFormOpen)
                ViewModel.Finish.IdentityForm.CancelCommand.Execute(null); // M3-38: Esc is Cancel, nothing written
            else if (ViewModel.Start.IsCreateGitOpen)
                ViewModel.Start.CloseCreateGitCommand.Execute(null);
            else if (ViewModel.Board.Consent.IsOpen)
                ViewModel.Board.Consent.CancelCommand.Execute(null);
            else if (ViewModel.Conversation.Consent.IsOpen)
                ViewModel.Conversation.Consent.CancelCommand.Execute(null);
        });
        Root.GettingFocus += OnRootGettingFocus;
        // The accelerators are not tooltips: their keys are shown where the frames draw them (keycaps).
        Root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
    }

    /// <summary>
    /// S11 F6: the next (or previous) region that can take focus, in the order title bar (the Pause, when shown), navigation
    /// (its selected item), page (its first focusable element); a region with nothing to focus is passed over.
    /// </summary>
    private void MoveRegion(int step)
    {
        var regions = new Func<bool>[]
        {
            () => PauseButton.Visibility == Visibility.Visible && PauseButton.IsEnabled && PauseButton.Focus(FocusState.Keyboard),
            () => (Nav.SelectedItem as Control ?? SettingsItem).Focus(FocusState.Keyboard),
            // M3-22h: the ending banner, when shown, is the page region's first stop (gap5: Tab reaches it first on the page).
            () => (FocusManager.FindFirstFocusableElement(EndingSlot) ?? FocusManager.FindFirstFocusableElement(PageSlot)) is UIElement first
                  && first.Focus(FocusState.Keyboard),
        };
        var current = RegionOf(FocusManager.GetFocusedElement(Root.XamlRoot) as DependencyObject);
        if (current < 0)
            return; // review: focus is in an open flyout or menu; F6 leaves it alone (Esc closes it first)
        for (var i = 1; i <= regions.Length; i++)
        {
            if (regions[((current + step * i) % regions.Length + regions.Length) % regions.Length]())
                return;
        }
    }

    /// <summary>
    /// 0 title bar, 1 navigation, 2 page; the page when focus is nowhere yet (the next F6 then starts at the title bar) or
    /// elsewhere in the window (a banner); -1 when focus is not under the window's root at all (a flyout's or menu's popup).
    /// </summary>
    private int RegionOf(DependencyObject? focused)
    {
        if (focused is null)
            return 2;
        for (var node = focused; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, PageSlot) || ReferenceEquals(node, EndingSlot))
                return 2;
            if (ReferenceEquals(node, TitleBar))
                return 0;
            if (ReferenceEquals(node, Nav))
                return 1; // the pane: PageSlot sits inside Nav too, and was matched first
            if (ReferenceEquals(node, Root))
                return 2;
        }
        return -1;
    }

    /// <summary>
    /// M3-16 (CI walk, create-git-confirm): while the window's dialog layer is up, focus stays in it. Tab already cycles inside
    /// the layer (<c>TabFocusNavigation="Cycle"</c>), but focus that starts behind it (the window activated again, a press
    /// that landed on the page) could reach the page's buttons; such a move goes to the dialog's first element instead. Popups
    /// (a text box's menu) are not under the window's root and are left alone.
    /// </summary>
    private void OnRootGettingFocus(UIElement sender, GettingFocusEventArgs args)
    {
        if (Overlay.Visibility != Visibility.Visible || args.NewFocusedElement is not { } target || !Under(target, Root) || Under(target, Overlay))
            return;
        if (FocusManager.FindFirstFocusableElement(DialogHost) is DependencyObject first)
            args.TrySetNewFocusedElement(first);
    }

    private static bool Under(DependencyObject node, DependencyObject ancestor)
    {
        for (DependencyObject? at = node; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, ancestor))
                return true;
        }
        return false;
    }

    private void Add(VirtualKey key, VirtualKeyModifiers modifiers, Action action, bool whileModal = false)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            // While a dialog is open only Esc (and the Pause) acts; the rest of the window is behind it.
            if (ViewModel.IsModalOpen && key != VirtualKey.Escape && !whileModal)
                return;
            args.Handled = true;
            action();
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }
}

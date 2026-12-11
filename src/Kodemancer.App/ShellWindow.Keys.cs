using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App;

/// <summary>
/// Keyboard (S11): Ctrl+O open project, Ctrl+1..3 the pages, Ctrl+4 Needs you, Ctrl+, Settings, Ctrl+N new feature,
/// Alt+Left back, Esc closes the S3b overlay, the Autonomous consent dialog (M3-24) and the close dialog (M3-28, as Keep working), Ctrl+Shift+P the one Pause (M3-24 UI
/// part B; free in the S11 keymap, and it acts even while a dialog is open: stopping all work is never behind a dialog).
/// Tab order follows reading order; focus is never trapped outside a dialog.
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
        // The accelerators are not tooltips: their keys are shown where the frames draw them (keycaps).
        Root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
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

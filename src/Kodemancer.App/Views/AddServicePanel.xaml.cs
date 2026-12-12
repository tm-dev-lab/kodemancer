using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-15: "Add AI service" (gap2 SettingsConnection): pick a service, type the key (straight to Windows Credential Manager,
/// then the box is cleared), Connect tests it. The form, the result and a problem each Appear.
/// </summary>
public sealed partial class AddServicePanel : UserControl
{
    /// <summary>M3-22f: the advanced fields at their narrowest: Name 160, Address 200, Protocol 190 and the gaps.</summary>
    private const double AdvancedMinWidth = 160 + 200 + 190 + (2 * 10);

    private readonly MotionGate _motion;

    internal AddServicePanel(AddServiceViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        Narrow.KeepWidth(AdvancedScroller, AdvancedFields, AdvancedMinWidth); // M3-22f
        EscapeKey.Closes(this, () => ViewModel.IsOpen, ViewModel.CancelCommand); // M3-16: Esc is Cancel; focus returns to the opener
        KeysLiveTitleRun.Text = SettingsText.KeysLiveTitle + " ";
        KeysLiveBodyRun.Text = SettingsText.KeysLiveBody;
        viewModel.PropertyChanged += OnViewModelChanged;
    }

    public AddServiceViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AddServiceViewModel.IsOpen):
                ClearKey(); // review F-02: Cancel or Done leaves no typed key behind
                if (ViewModel.IsOpen)
                {
                    SettingsFeedback.Play(Form, MotionMoment.SettingsAppear, _motion);
                    FocusLater(Tiles);
                }
                else
                {
                    FocusLater(OpenButton);
                }
                break;
            case nameof(AddServiceViewModel.Stage):
                if (ViewModel.IsConnected)
                {
                    SettingsFeedback.Play(ConnectedBox, MotionMoment.SettingsAppear, _motion);
                    SettingsFeedback.Announce(DoneButton, ViewModel.ConnectedTitle, "km-settings-result"); // once, on the result
                    FocusLater(DoneButton);
                }
                break;
            case nameof(AddServiceViewModel.Preset):
                ClearKey(); // a key typed for another service is not kept for this one
                break;
            case nameof(AddServiceViewModel.Problem):
                if (ViewModel.Problem is { } problem)
                {
                    SettingsFeedback.Play(ProblemBox, MotionMoment.SettingsAppear, _motion);
                    SettingsFeedback.Announce(Tiles, problem.Title, "km-settings-result");
                }
                break;
            case nameof(AddServiceViewModel.KeyStored):
                if (ViewModel.KeyStored)
                    SettingsFeedback.Play(SavedLock, MotionMoment.KeyStateChanges, _motion);
                break;
        }
    }

    /// <summary>Focus after layout: the element has only just become visible.</summary>
    private void FocusLater(Control control) =>
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => control.Focus(FocusState.Programmatic));

    /// <summary>
    /// A tile chosen by click, arrow keys or UI Automation (a radio group's behaviour): picks it. The view model's own change of
    /// <see cref="AddServiceViewModel.Preset"/> comes back here too and is ignored, as is a cleared selection.
    /// </summary>
    private void OnTileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Tiles.SelectedItem is ServicePreset preset && !ReferenceEquals(preset, ViewModel.Preset))
            ViewModel.PickCommand.Execute(preset);
    }

    private void OnSaveKeyClick(object sender, RoutedEventArgs e) => SaveKey();

    private void OnKeyBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        SaveKey();
    }

    /// <summary>Empties the key box (the page is left, the form closes or another service is picked: review F-02).</summary>
    public void ClearKey() => KeyBox.Password = string.Empty;

    /// <summary>The key leaves the box for the store at once; the box is emptied when it was stored.</summary>
    private void SaveKey()
    {
        if (ViewModel.SaveKey(KeyBox.Password))
            KeyBox.Password = string.Empty;
    }
}

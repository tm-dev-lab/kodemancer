using System.ComponentModel;
using Kodemancer.App.Platform;
using Kodemancer.Presentation.Settings;
using Kodemancer.Presentation.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Kodemancer.App.Views;

/// <summary>
/// M3-15: "AI services": one row per connection (status, key entry, Test, problem) and the add flow below. A typed key goes
/// from the box straight to the store and the box is cleared; it is never kept, shown or logged here.
/// </summary>
public sealed partial class ServicesCard : UserControl
{
    private readonly MotionGate _motion;
    private readonly Dictionary<UIElement, RowHook> _hooks = [];
    private readonly AddServicePanel _add;

    internal ServicesCard(SettingsViewModel viewModel, MotionGate motion)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _motion = motion ?? throw new ArgumentNullException(nameof(motion));
        InitializeComponent();
        _add = new AddServicePanel(viewModel.Connections.Add, motion);
        AddHost.Content = _add;
    }

    public SettingsViewModel ViewModel { get; }

    private void OnRowSaveKeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PasswordBox box, DataContext: ConnectionRowViewModel row })
            SaveKey(row, box);
    }

    private void OnRowKeyBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || sender is not PasswordBox { DataContext: ConnectionRowViewModel row } box)
            return;
        e.Handled = true;
        SaveKey(row, box);
    }

    private static void SaveKey(ConnectionRowViewModel row, PasswordBox box)
    {
        if (row.SaveKey(box.Password))
            box.Password = string.Empty;
    }

    private void OnRowPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not FrameworkElement element || SettingsFeedback.ItemOf(sender, args) is not ConnectionRowViewModel row)
            return;
        element.DataContext = row; // the row's own handlers (Save key, Enter) read it
        Unhook(element);
        ClearKey(element); // a recycled row never shows another row's typed key (review F-02)
        var hook = new RowHook(this, element, row);
        _hooks[element] = hook;
        hook.SetKeyWords();
    }

    private void OnRowClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        ClearKey(args.Element);
        Unhook(args.Element);
    }

    /// <summary>Empties every key box of the card (the page is left: review F-02).</summary>
    public void ClearKeys()
    {
        foreach (var element in _hooks.Keys)
            ClearKey(element);
        _add.ClearKey();
    }

    private static void ClearKey(UIElement element)
    {
        if (element is FrameworkElement root && root.FindName("KeyBox") is PasswordBox box)
            box.Password = string.Empty;
    }

    private void Unhook(UIElement element)
    {
        if (_hooks.Remove(element, out var old))
            old.Detach();
    }

    /// <summary>One prepared row's subscriptions: the state cross-fade, the problem's Appear and the key line's words.</summary>
    private sealed class RowHook
    {
        private readonly ServicesCard _card;
        private readonly FrameworkElement _element;
        private readonly ConnectionRowViewModel _row;

        public RowHook(ServicesCard card, FrameworkElement element, ConnectionRowViewModel row)
        {
            (_card, _element, _row) = (card, element, row);
            row.StatusSettled += OnSettled;
            row.PropertyChanged += OnRowChanged;
        }

        public void Detach()
        {
            _row.StatusSettled -= OnSettled;
            _row.PropertyChanged -= OnRowChanged;
        }

        /// <summary>"A new key for <b>name</b> replaces the saved one." (or "<b>name</b> needs your key.").</summary>
        public void SetKeyWords()
        {
            if (_element.FindName("KeyLeadRun") is Run lead)
                lead.Text = _row.KeyLead;
            if (_element.FindName("KeyNameRun") is Run name)
                name.Text = _row.Name;
            if (_element.FindName("KeyRestRun") is Run rest)
                rest.Text = _row.KeyRest;
        }

        /// <summary>A test or a key save settled: the state word cross-fades and Narrator hears it once (a real change only).</summary>
        private void OnSettled(RowStatus status)
        {
            if (_element.FindName("StatusArea") is UIElement area)
                SettingsFeedback.Play(area, MotionMoment.KeyStateChanges, _card._motion);
            if (_element.FindName("MoreButton") is UIElement more)
                SettingsFeedback.Announce(more, SettingsText.StatusNotice(_row.Name, _row.StatusText), "km-settings-status");
        }

        private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ConnectionRowViewModel.Status))
                SetKeyWords();
            else if (e.PropertyName is nameof(ConnectionRowViewModel.IsKeyEntryOpen) && !_row.IsKeyEntryOpen)
                ClearKey(_element); // review F-02: the entry closed, the typed key goes with it
            else if (e.PropertyName is nameof(ConnectionRowViewModel.Problem) && _row.Problem is { } shown
                && _element.FindName("ProblemArea") is UIElement problem)
            {
                SettingsFeedback.Play(problem, MotionMoment.SettingsAppear, _card._motion);
                if (_element.FindName("MoreButton") is UIElement more)
                    SettingsFeedback.Announce(more, shown.Title, "km-settings-result"); // once, when the problem appears
            }
        }
    }
}
